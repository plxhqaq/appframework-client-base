using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Instrument;
using AppFramework.UI.Notifications;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 仪器分区子 VM：持有仪器实例集合与插件类型下拉，负责仪器实例的新增/删除/配置读写；
    /// 工位行按模块能力声明绑定仪器实例（测试时按绑定解析），增删改名经宿主同步工位引用。
    /// </summary>
    public class InstrumentSectionViewModel : ViewModelBase
    {
        private readonly HardwareSettingViewModel _p;
        private readonly IReadOnlyList<IInstrumentPluginDescriptor> _plugins;

        public InstrumentSectionViewModel(HardwareSettingViewModel parent, IReadOnlyList<IInstrumentPluginDescriptor> plugins)
        {
            _p = parent;
            _plugins = plugins;
            TypeOptions = plugins
                .Select(d => new PluginTypeOption(d.TypeId, d.DisplayNameKey))
                .ToList();
        }

        /// <summary>仪器实例配置行集合（支持新增/修改/删除；可为空表示未配置仪器）</summary>
        public ObservableCollection<InstrumentSettingItemViewModel> Items { get; } = [];

        /// <summary>仪器插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> TypeOptions { get; }

        /// <summary>新增仪器：默认类型取首个描述符，名称自动生成唯一编号，参数取描述符默认值</summary>
        public void Add()
        {
            IInstrumentPluginDescriptor? descriptor = _plugins.FirstOrDefault();
            if (descriptor is null)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationInstrumentPluginMissing"]);
                return;
            }

            Items.Add(_p.CreateInstrumentItem(new InstrumentInstanceConfig
            {
                Name = HardwareSettingViewModel.GenerateUniqueName(
                    HardwareSettingViewModel.GetDefaultNamePrefix("HSW_InstrumentDefaultNamePrefix", "Instrument"),
                    Items.Select(i => i.Name)),
                TypeId = descriptor.TypeId,
            }));
            _p.RefreshAllStationDeviceOptions();
        }

        /// <summary>删除仪器：引用被删实例的工位回退本模块允许的第一个仪器（无则未绑定）</summary>
        public void Remove(InstrumentSettingItemViewModel? instrument)
        {
            if (instrument is null)
            {
                return;
            }

            Items.Remove(instrument);
            _p.RefreshAllStationDeviceOptions();
            _p.FallBackStationsInstrument(instrument.Name);
        }

        /// <summary>从配置加载仪器实例（可为空；空表示未配置仪器）</summary>
        public void Load(List<InstrumentInstanceConfig>? configs)
        {
            Items.Clear();
            foreach (InstrumentInstanceConfig instrumentConfig in configs ?? [])
            {
                Items.Add(_p.CreateInstrumentItem(instrumentConfig));
            }
        }

        /// <summary>导出为配置列表（供分段细粒度 Update 写盘）</summary>
        public List<InstrumentInstanceConfig> ToConfigs() => Items.Select(i => i.ToConfig()).ToList();
    }
}
