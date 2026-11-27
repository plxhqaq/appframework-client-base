using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.UI.Notifications;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 伺服压机分区子 VM：持有压机实例集合、名称下拉与插件类型下拉，负责实例的
    /// 新增/删除/配置读写；跨类联动（工位 ServoPressName 引用同步、能力过滤）经宿主协调者处理。
    ///
    /// 与 PLC 分区的差异：压机实例**允许为空**（未装压机的分支、或只用旧 PLC 路径的现场），
    /// 因此不补默认行、删除不保底——空清单即「本系统不使用伺服压机」。
    /// </summary>
    public class ServoPressSectionViewModel : ViewModelBase
    {
        private readonly HardwareSettingViewModel _p;
        private readonly IReadOnlyList<IServoPressPluginDescriptor> _plugins;

        public ServoPressSectionViewModel(HardwareSettingViewModel parent, IReadOnlyList<IServoPressPluginDescriptor> plugins)
        {
            _p = parent;
            _plugins = plugins;
            TypeOptions = plugins
                .Select(d => new PluginTypeOption(d.TypeId, d.DisplayNameKey))
                .ToList();
        }

        /// <summary>伺服压机实例配置行集合（支持新增/修改/删除）</summary>
        public ObservableCollection<ServoPressSettingItemViewModel> Items { get; } = [];

        /// <summary>伺服压机名称列表（供工位下拉选择；随集合增删改名同步重建）</summary>
        public ObservableCollection<string> Names { get; } = [];

        /// <summary>伺服压机插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> TypeOptions { get; }

        /// <summary>新增压机：默认类型取首个描述符，名称自动生成唯一编号，参数取描述符默认值</summary>
        public void Add()
        {
            IServoPressPluginDescriptor? descriptor = _plugins.FirstOrDefault();
            if (descriptor is null)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationServoPressRequired"]);
                return;
            }

            Items.Add(_p.CreateServoPressItem(new ServoPressInstanceConfig
            {
                Name = HardwareSettingViewModel.GenerateUniqueName(
                    HardwareSettingViewModel.GetDefaultNamePrefix("HSW_ServoPressDefaultNamePrefix", "ServoPress"),
                    Items.Select(p => p.Name)),
                TypeId = descriptor.TypeId,
            }));
            RebuildNames();

            // 新增实例后给「能力允许但尚未绑定」的工位补上：否则下拉有选项、选中项却始终为空
            _p.FillUnboundStationsServoPress();
        }

        /// <summary>删除压机：引用被删实例的工位回退本模块允许的第一个（无则清空）</summary>
        public void Remove(ServoPressSettingItemViewModel? servoPress)
        {
            if (servoPress is null)
            {
                return;
            }

            Items.Remove(servoPress);
            RebuildNames();
            _p.FallBackStationsServoPress(servoPress.Name);
        }

        /// <summary>重建压机名称下拉（原地刷新，保留集合实例引用）</summary>
        public void RebuildNames()
        {
            Names.Clear();
            foreach (ServoPressSettingItemViewModel servoPress in Items)
            {
                Names.Add(servoPress.Name);
            }

            _p.RefreshAllStationDeviceOptions();
        }

        /// <summary>
        /// 从配置加载压机实例（空列表保持空清单：不补默认行）。
        /// 本分支未装配任何伺服压机插件（安装器裁剪）时同样保持空清单——裁剪掉的硬件不参与初始化创建。
        /// </summary>
        public void Load(List<ServoPressInstanceConfig>? configs)
        {
            Items.Clear();
            if (_plugins.Count == 0 || configs is not { Count: > 0 })
            {
                return;
            }

            foreach (ServoPressInstanceConfig config in configs)
            {
                Items.Add(_p.CreateServoPressItem(config));
            }
        }

        /// <summary>导出为配置列表（供分段细粒度 Update 写盘）</summary>
        public List<ServoPressInstanceConfig> ToConfigs() => Items.Select(p => p.ToConfig()).ToList();

        /// <summary>参数面板校验结果聚合（空 = 通过；宿主保存前调用）</summary>
        public List<string> ValidateParameters()
        {
            List<string> errors = [];
            foreach (ServoPressSettingItemViewModel item in Items)
            {
                if (item.ParametersPanel is { } panel)
                {
                    errors.AddRange(panel.Validate());
                }
            }

            return errors;
        }
    }
}
