using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.UI.Notifications;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// PLC 分区子 VM：持有 PLC 连接实例集合、名称下拉与插件类型下拉，负责 PLC 实例的
    /// 新增/删除/默认行兜底/配置读写；跨类联动（工位 PLC 引用同步、能力过滤）经宿主协调者处理。
    /// </summary>
    public class PlcSectionViewModel : ViewModelBase
    {
        private readonly HardwareSettingViewModel _p;
        private readonly IReadOnlyList<IPlcPluginDescriptor> _plugins;

        public PlcSectionViewModel(HardwareSettingViewModel parent, IReadOnlyList<IPlcPluginDescriptor> plugins)
        {
            _p = parent;
            _plugins = plugins;
            TypeOptions = plugins
                .Select(d => new PluginTypeOption(d.TypeId, d.DisplayNameKey))
                .ToList();
        }

        /// <summary>PLC 连接实例配置行集合（支持新增/修改/删除）</summary>
        public ObservableCollection<PlcSettingItemViewModel> Items { get; } = [];

        /// <summary>PLC 名称列表（供工位下拉选择；随集合增删改名同步重建）</summary>
        public ObservableCollection<string> Names { get; } = [];

        /// <summary>PLC 插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> TypeOptions { get; }

        /// <summary>新增 PLC：默认类型取首个描述符，名称自动生成唯一编号，参数取描述符默认值</summary>
        public void Add()
        {
            IPlcPluginDescriptor? descriptor = _plugins.FirstOrDefault();
            if (descriptor is null)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationPlcRequired"]);
                return;
            }

            Items.Add(_p.CreatePlcItem(new PlcConnectionConfig
            {
                Name = HardwareSettingViewModel.GenerateUniqueName(
                    HardwareSettingViewModel.GetDefaultNamePrefix("HSW_PlcDefaultNamePrefix", "PLC"),
                    Items.Select(p => p.Name)),
                TypeId = descriptor.TypeId,
            }));
            RebuildNames();
        }

        /// <summary>删除 PLC：至少保留 1 个；引用被删实例的工位回退第一个 PLC</summary>
        public void Remove(PlcSettingItemViewModel? plc)
        {
            if (plc is null)
            {
                return;
            }

            if (Items.Count <= 1)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationPlcRequired"]);
                return;
            }

            Items.Remove(plc);
            RebuildNames();
            _p.FallBackStationsPlc(plc.Name);
        }

        /// <summary>重建 PLC 名称下拉（原地刷新，保留集合实例引用）</summary>
        public void RebuildNames()
        {
            Names.Clear();
            foreach (PlcSettingItemViewModel plc in Items)
            {
                Names.Add(plc.Name);
            }

            _p.RefreshAllStationDeviceOptions();
        }

        /// <summary>空列表兜底：由首个 PLC 描述符构建默认行</summary>
        public PlcConnectionConfig CreateDefault()
        {
            IPlcPluginDescriptor? descriptor = _plugins.FirstOrDefault();
            return descriptor is null
                ? new PlcConnectionConfig()
                : new PlcConnectionConfig
                {
                    Name = HardwareSettingViewModel.GenerateUniqueName(
                        HardwareSettingViewModel.GetDefaultNamePrefix("HSW_PlcDefaultNamePrefix", "PLC"), []),
                    TypeId = descriptor.TypeId
                };
        }

        /// <summary>
        /// 从配置加载 PLC 实例（空列表补默认行，保证至少 1 个）。
        /// 本分支未装配任何 PLC 插件（安装器裁剪）时保持空清单：不补默认行、不载入历史配置，
        /// 保存时以空段落盘完成清理——裁剪掉的硬件不参与初始化创建。
        /// </summary>
        public void Load(List<PlcConnectionConfig>? configs)
        {
            Items.Clear();
            if (_plugins.Count == 0)
            {
                return;
            }

            List<PlcConnectionConfig> plcConfigs = configs is { Count: > 0 } ? configs : [CreateDefault()];
            foreach (PlcConnectionConfig config in plcConfigs)
            {
                Items.Add(_p.CreatePlcItem(config));
            }
        }

        /// <summary>导出为配置列表（供分段细粒度 Update 写盘）</summary>
        public List<PlcConnectionConfig> ToConfigs() => Items.Select(p => p.ToConfig()).ToList();
    }
}
