using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.UI.Notifications;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 采集器分区子 VM：持有采集器实例集合、名称下拉与插件类型下拉，负责采集器实例的
    /// 新增/删除/默认行兜底/配置读写；跨类联动（工位引用同步、能力过滤）经宿主协调者处理。
    /// </summary>
    public class CollectorSectionViewModel : ViewModelBase
    {
        private readonly HardwareSettingViewModel _p;
        private readonly IReadOnlyList<ICollectorPluginDescriptor> _plugins;

        public CollectorSectionViewModel(HardwareSettingViewModel parent, IReadOnlyList<ICollectorPluginDescriptor> plugins)
        {
            _p = parent;
            _plugins = plugins;
            TypeOptions = plugins
                .Select(d => new PluginTypeOption(d.TypeId, d.DisplayNameKey))
                .ToList();
        }

        /// <summary>采集器实例配置行集合（支持新增/修改/删除）</summary>
        public ObservableCollection<CollectorSettingItemViewModel> Items { get; } = [];

        /// <summary>采集器名称列表（供工位下拉选择；随集合增删改名同步重建）</summary>
        public ObservableCollection<string> Names { get; } = [];

        /// <summary>
        /// 采集器新建默认名的通用本地化前缀（不再带 FY072-/C2A4- 型别前缀，因现采集器有多类）。
        /// 资源缺失时回退英文 Collector。
        /// </summary>
        private static string DefaultNamePrefix
        {
            get
            {
                string prefix = LanguageManager.Instance["HSW_CollectorDefaultNamePrefix"];
                return string.IsNullOrWhiteSpace(prefix) ? "Collector" : prefix;
            }
        }

        /// <summary>采集器插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> TypeOptions { get; }

        /// <summary>新增采集器：默认类型取首个描述符，名称自动生成唯一编号，参数取描述符默认值</summary>
        public void Add()
        {
            ICollectorPluginDescriptor? descriptor = _plugins.FirstOrDefault();
            if (descriptor is null)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationCollectorRequired"]);
                return;
            }

            CollectorSettingItemViewModel item = _p.CreateCollectorItem(new CollectorConfig
            {
                Name = HardwareSettingViewModel.GenerateUniqueName(DefaultNamePrefix, Items.Select(c => c.Name)),
                TypeId = descriptor.TypeId,
            });

            // 新增行默认类型即 C2A4 时（裁剪分支可能把 C2A4 排在插件首位）也错开从站号，
            // 避免多卡全取描述符默认值 1。
            _p.AssignUnusedC2A4SlaveId(item);
            Items.Add(item);
            RebuildNames();
        }

        /// <summary>删除采集器：至少保留 1 个；引用被删实例的工位回退第一个采集器（含默认通道）</summary>
        public void Remove(CollectorSettingItemViewModel? collector)
        {
            if (collector is null)
            {
                return;
            }

            if (Items.Count <= 1)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationCollectorRequired"]);
                return;
            }

            Items.Remove(collector);
            RebuildNames();
            _p.FallBackStationsCollector(collector.Name);
        }

        /// <summary>重建采集器名称下拉（原地刷新，保留集合实例引用以支持工位下拉绑定）</summary>
        public void RebuildNames()
        {
            Names.Clear();
            foreach (CollectorSettingItemViewModel collector in Items)
            {
                Names.Add(collector.Name);
            }

            _p.RefreshAllStationDeviceOptions();
        }

        /// <summary>空列表兜底：由首个采集器描述符构建默认行（通用名 {前缀}-1，参数取描述符默认值）</summary>
        public CollectorConfig CreateDefault()
        {
            ICollectorPluginDescriptor? descriptor = _plugins.FirstOrDefault();
            return descriptor is null
                ? new CollectorConfig()
                : new CollectorConfig { Name = HardwareSettingViewModel.GenerateUniqueName(DefaultNamePrefix, []), TypeId = descriptor.TypeId };
        }

        /// <summary>
        /// 从配置加载采集器实例（空列表补默认行，保证至少 1 个）；不清名称下拉（由宿主统一重建）。
        /// 本分支未装配任何采集器插件（安装器裁剪）时保持空清单：不补默认行、不载入历史配置，
        /// 保存时以空段落盘完成清理——裁剪掉的硬件不参与初始化创建。
        /// </summary>
        public void Load(List<CollectorConfig>? configs)
        {
            Items.Clear();
            if (_plugins.Count == 0)
            {
                return;
            }

            List<CollectorConfig> collectorConfigs = configs is { Count: > 0 } ? configs : [CreateDefault()];
            foreach (CollectorConfig config in collectorConfigs)
            {
                Items.Add(_p.CreateCollectorItem(config));
            }
        }

        /// <summary>导出为配置列表（供分段细粒度 Update 写盘）</summary>
        public List<CollectorConfig> ToConfigs() => Items.Select(c => c.ToConfig()).ToList();
    }
}
