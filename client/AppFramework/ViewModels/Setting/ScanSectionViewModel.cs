using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Scan.Plugins;
using AppFramework.UI.Notifications;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 扫码枪分区子 VM：持有扫码枪实例集合、名称下拉（首项空串表示未绑定）、插件类型下拉与
    /// 取码方式下拉，负责扫码枪实例的新增/删除/配置读写与 USB 单例约束；
    /// 跨类联动（工位扫码枪引用同步、能力过滤）经宿主协调者处理。
    /// </summary>
    public class ScanSectionViewModel : ViewModelBase
    {
        private readonly HardwareSettingViewModel _p;
        private readonly IReadOnlyList<IScanPluginDescriptor> _plugins;

        public ScanSectionViewModel(HardwareSettingViewModel parent, IReadOnlyList<IScanPluginDescriptor> plugins)
        {
            _p = parent;
            _plugins = plugins;
            TypeOptions = plugins
                .Select(d => new PluginTypeOption(d.TypeId, d.DisplayNameKey))
                .ToList();
            CodeRoutingModeOptions =
            [
                new CodeRoutingModeOption(ScanCodeRoutingMode.IdentifySwitch, "HSW_CodeMode_IdentifySwitch"),
                new CodeRoutingModeOption(ScanCodeRoutingMode.FirstIdle, "HSW_CodeMode_FirstIdle"),
            ];
        }

        /// <summary>扫码枪实例配置行集合（支持新增/修改/删除；可为空表示未配置扫码枪）</summary>
        public ObservableCollection<ScanSettingItemViewModel> Items { get; } = [];

        /// <summary>扫码枪名称列表（供工位下拉选择；首项空串表示未绑定；随集合增删改名同步重建）</summary>
        public ObservableCollection<string> Names { get; } = [];

        /// <summary>扫码枪插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> TypeOptions { get; }

        /// <summary>取码方式下拉选项（枚举值 + 本地化显示名）</summary>
        public IReadOnlyList<CodeRoutingModeOption> CodeRoutingModeOptions { get; }

        /// <summary>新增扫码枪：默认类型取首个描述符，名称自动生成唯一编号，参数取描述符默认值</summary>
        public void Add()
        {
            IScanPluginDescriptor? descriptor = _plugins.FirstOrDefault();
            if (descriptor is null)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationScannerPluginMissing"]);
                return;
            }

            Items.Add(_p.CreateScannerItem(new ScanInstanceConfig
            {
                Name = HardwareSettingViewModel.GenerateUniqueName(
                    HardwareSettingViewModel.GetDefaultNamePrefix("HSW_ScannerDefaultNamePrefix", "Scanner"),
                    Items.Select(s => s.Name)),
                TypeId = descriptor.TypeId,
            }));
            RebuildNames();
        }

        /// <summary>删除扫码枪：绑定该枪的工位回退未绑定（空）</summary>
        public void Remove(ScanSettingItemViewModel? scanner)
        {
            if (scanner is null)
            {
                return;
            }

            Items.Remove(scanner);
            RebuildNames();
            _p.FallBackStationsScanner(scanner.Name);
        }

        /// <summary>是否存在其他 USB 扫码枪实例（USB 底层为全局键盘钩子，仅允许创建一个）</summary>
        public bool HasOtherUsb(ScanSettingItemViewModel self)
            => Items.Any(s => !ReferenceEquals(s, self)
                && string.Equals(s.TypeId, HardwareDeviceTypes.ScanUsb, StringComparison.Ordinal));

        /// <summary>
        /// 重建扫码枪名称下拉（首项空串表示未绑定）：先追加新名称再移除已失效名称，
        /// 增量同步保留集合实例引用，避免清空重建导致工位扫码枪选择被重置。
        /// </summary>
        public void RebuildNames()
        {
            if (Names.Count == 0)
            {
                Names.Add(string.Empty);
            }

            for (int i = 0; i < Items.Count; i++)
            {
                if (!Names.Contains(Items[i].Name, StringComparer.OrdinalIgnoreCase))
                {
                    Names.Insert(Math.Min(i + 1, Names.Count), Items[i].Name);
                }
            }

            for (int i = Names.Count - 1; i >= 1; i--)
            {
                if (!Items.Any(s => string.Equals(s.Name, Names[i], StringComparison.OrdinalIgnoreCase)))
                {
                    Names.RemoveAt(i);
                }
            }

            _p.RefreshAllStationDeviceOptions();
        }

        /// <summary>从配置加载扫码枪实例（可为空；空表示未配置扫码枪）</summary>
        public void Load(List<ScanInstanceConfig>? configs)
        {
            Items.Clear();
            foreach (ScanInstanceConfig scanConfig in configs ?? [])
            {
                Items.Add(_p.CreateScannerItem(scanConfig));
            }
        }

        /// <summary>导出为配置列表（供分段细粒度 Update 写盘）</summary>
        public List<ScanInstanceConfig> ToConfigs() => Items.Select(s => s.ToConfig()).ToList();
    }
}
