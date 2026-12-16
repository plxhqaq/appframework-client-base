using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module;
using AppFramework.Orchestration.Stations.Models;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 工位分区子 VM：持有每工位配置行集合与模块下拉，负责按数量增删工位行、
    /// 由配置构建工位行（采集器/仪器/通道/PLC/扫码枪引用按回退规则规范化）与保存映射
    /// （按索引保留 ProfileName 与 StationIdentifyCode）；通道重建与跨类能力过滤等
    /// 联动由宿主协调者统一处理（共享抑制标志与描述符解析）。
    /// </summary>
    public class StationSectionViewModel : ViewModelBase
    {
        private readonly HardwareSettingViewModel _p;

        public StationSectionViewModel(HardwareSettingViewModel parent, IReadOnlyList<ITestModuleDescriptor> modules)
        {
            _p = parent;
            ModuleOptions = modules
                .Select(m => new PluginTypeOption(m.ModuleId, m.DisplayNameKey))
                .ToList();
        }

        /// <summary>每工位配置行集合（与宿主 StationCount 同步）</summary>
        public ObservableCollection<StationSettingItemViewModel> Items { get; } = [];

        /// <summary>工位「模块」下拉选项（源 = 模块注册表清单；TypeId 承载 ModuleId）</summary>
        public IReadOnlyList<PluginTypeOption> ModuleOptions { get; }

        /// <summary>从配置加载工位配置行（数量按 stationCount 生效，引用按回退规则规范化）</summary>
        public void Load(int stationCount, List<StationHardwareConfig>? stationConfigs)
        {
            Items.Clear();
            List<StationHardwareConfig> configs = stationConfigs ?? [];
            for (int i = 0; i < stationCount; i++)
            {
                Items.Add(CreateStationItem(configs.Count > i ? configs[i] : null, i + 1));
            }
        }

        /// <summary>工位数量变化时同步增删工位配置行</summary>
        internal void SyncStationCollection(int count)
        {
            while (Items.Count > count)
            {
                Items.RemoveAt(Items.Count - 1);
            }

            while (Items.Count < count)
            {
                Items.Add(CreateStationItem(null, Items.Count + 1));
            }
        }

        /// <summary>由配置或默认值构建单个工位配置行（采集器/仪器/通道/PLC/扫码枪引用按回退规则规范化并记录日志）</summary>
        private StationSettingItemViewModel CreateStationItem(StationHardwareConfig? config, int stationNumber)
        {
            StationSettingItemViewModel item = new(_p)
            {
                StationName = config?.StationName is { Length: > 0 } name ? name : $"Station{stationNumber}",
            };

            // 模块归属（空/旧配置回退首个模块；后续引用解析按该模块的能力集过滤）
            item.SetModuleIdCore(config?.ModuleId is { Length: > 0 } moduleId
                ? moduleId
                : _p.DefaultModule?.ModuleId ?? string.Empty);

            // 采集器引用回退 + 通道规范化（按本工位模块能力过滤：模块不使用采集器时清空，
            // 不回退首实例——否则切换测试类型后旧模块的残留绑定会被回填并重新落盘）
            string? configuredCollector = config?.CollectorName;
            string collectorName = _p.ResolveStationCollectorName(item, configuredCollector);
            item.SetCollectorNameCore(collectorName);
            item.SetSelectedChannelsCore(collectorName.Length > 0 ? config?.Channels ?? [] : []);
            _p.RefreshStationChannels(item);
            if (configuredCollector is { Length: > 0 } && !string.Equals(configuredCollector, collectorName, StringComparison.Ordinal))
            {
                AppLogger.Warn(
                    $"工位 {item.StationName} 引用的采集器 {configuredCollector} 不存在或不被当前模块允许，已{(collectorName.Length > 0 ? $"回退为 {collectorName}" : "清空")}",
                    "Setting", category: LogCategory.Config);
            }

            // PLC 引用回退（按本工位模块能力过滤：模块不使用 PLC 时清空）
            string? configuredPlc = config?.PlcName;
            string plcName = _p.ResolveStationPlcName(item, configuredPlc);
            item.SetPlcNameCore(plcName);
            if (configuredPlc is { Length: > 0 } && !string.Equals(configuredPlc, plcName, StringComparison.Ordinal))
            {
                AppLogger.Warn(
                    $"工位 {item.StationName} 引用的 PLC {configuredPlc} 不存在或不被当前模块允许，已{(plcName.Length > 0 ? $"回退为 {plcName}" : "清空")}",
                    "Setting", category: LogCategory.Config);
            }

            // 伺服压机绑定（按本工位模块能力过滤：模块不使用压机时清空）。
            // 压机与 PLC 分列：旧配置只填了 PlcName 时此处为空，运行时按回退规则走 PLC 路径。
            string? configuredServoPress = config?.ServoPressName;
            string servoPressName = _p.ResolveStationServoPressName(item, configuredServoPress);
            item.SetServoPressNameCore(servoPressName);
            if (configuredServoPress is { Length: > 0 } && !string.Equals(configuredServoPress, servoPressName, StringComparison.Ordinal))
            {
                AppLogger.Warn(
                    $"工位 {item.StationName} 引用的伺服压机 {configuredServoPress} 不存在或不被当前模块允许，已{(servoPressName.Length > 0 ? $"回退为 {servoPressName}" : "清空")}",
                    "Setting", category: LogCategory.Config);
            }

            // 扫码枪绑定（空 = 未绑定；无效引用回退未绑定）
            string? configuredScanner = config?.ScannerName;
            string scannerName = _p.ResolveScannerName(configuredScanner);
            item.SetScannerNameCore(scannerName);
            if (configuredScanner is { Length: > 0 } && !string.Equals(configuredScanner, scannerName, StringComparison.Ordinal))
            {
                AppLogger.Warn($"工位 {item.StationName} 绑定的扫码枪 {configuredScanner} 不存在，已回退为未绑定", "Setting", category: LogCategory.Config);
            }

            // 仪器绑定（空/无效/类型不被模块允许 → 回退本模块允许的第一个仪器；无则未绑定）
            string? configuredInstrument = config?.InstrumentName;
            string instrumentName = _p.ResolveStationInstrumentName(item, configuredInstrument);
            item.SetInstrumentNameCore(instrumentName);
            if (configuredInstrument is { Length: > 0 } && !string.Equals(configuredInstrument, instrumentName, StringComparison.Ordinal))
            {
                AppLogger.Warn(
                    $"工位 {item.StationName} 绑定的仪器 {configuredInstrument} 不存在或不被允许，已回退为 {(instrumentName.Length > 0 ? instrumentName : "未绑定")}",
                    "Setting", category: LogCategory.Config);
            }

            item.PlcStationNumber = config?.PlcStationNumber ?? 0;

            // Android 显式绑定：仅接受配置写明且类型允许的名称；空/无效均保持未绑定。
            string? configuredAndroidDevice = config?.AndroidDeviceName;
            string androidDeviceName = _p.ResolveStationAndroidDeviceName(item, configuredAndroidDevice);
            item.SetAndroidDeviceNameCore(androidDeviceName);
            if (configuredAndroidDevice is { Length: > 0 }
                && !string.Equals(configuredAndroidDevice, androidDeviceName, StringComparison.Ordinal))
            {
                AppLogger.Warn(
                    $"工位 {item.StationName} 绑定的 Android 设备 {configuredAndroidDevice} 不存在或不被允许，已回退为未绑定",
                    "Setting", category: LogCategory.Config);
            }

            // 图表外观（7 项）
            item.ChartTitle = config?.ChartTitle ?? string.Empty;
            item.ChartXAxisTitle = config?.ChartXAxisTitle ?? string.Empty;
            item.ChartYAxisTitle = config?.ChartYAxisTitle ?? string.Empty;
            item.DefaultXMin = config?.DefaultXMin ?? 0;
            item.DefaultXMax = config?.DefaultXMax ?? 10;
            item.DefaultYMin = config?.DefaultYMin ?? 0;
            item.DefaultYMax = config?.DefaultYMax ?? 10;
            item.ChartFontSize = config?.ChartFontSize ?? 16;

            // 按模块能力填充本工位可选设备实例清单
            _p.RefreshStationDeviceOptions(item);

            // 模块专属参数段由模块工位设置面板接管编辑与序列化。
            item.ModuleSectionJson = config?.ModuleSectionJson;
            _p.InitializeStationModulePanel(item);

            return item;
        }

        /// <summary>
        /// 写入工位段配置到目标对象（StationSettings）：按索引保留 ProfileName 与 StationIdentifyCode
        /// （档案选择由工位页持久化；识别码以最新配置为准，避免本页旧副本覆盖工位页刚刷新的码）。
        /// 保存前按模块能力做最后一次兜底清理：切换测试类型后旧模块残留的硬件绑定/通道不得重新写盘。
        /// </summary>
        public void WriteTo(StationSettings settings, List<StationHardwareConfig> previousStations)
        {
            settings.Stations = Items.Select((station, i) =>
            {
                ModuleCapabilities? caps = _p.ResolveStationModule(station.ModuleId)?.Capabilities;
                _p.ClearStationBindingsNotAllowed(station, caps);
                // Android 为显式 opt-in：普通模块即使残留旧引用也须清空；Android 模块保存前再次按名称/类型校验。
                station.SetAndroidDeviceNameCore(caps?.ShowsAndroidDevice == true
                    ? _p.ResolveStationAndroidDeviceName(station, station.AndroidDeviceName)
                    : string.Empty);

                // 模块不使用采集通道（或未绑定采集器）时不写通道：避免回退规则把旧通道“复活”
                bool hasCollector = (caps is null || caps.UsesCollectorChannels) && station.CollectorName.Length > 0;

                StationHardwareConfig config = new()
                {
                    StationName = station.StationName,
                    ModuleId = station.ModuleId,
                    ProfileName = i < previousStations.Count ? previousStations[i].ProfileName : string.Empty,
                    StationIdentifyCode = i < previousStations.Count && !string.IsNullOrWhiteSpace(previousStations[i].StationIdentifyCode)
                        ? previousStations[i].StationIdentifyCode
                        : StationIdentifyCode.Create(),
                    CollectorName = hasCollector ? station.CollectorName : string.Empty,
                    Channels = hasCollector ? [.. station.SelectedChannels] : [],
                    PlcName = station.PlcName,
                    ServoPressName = station.ServoPressName,
                    ScannerName = station.ScannerName,
                    InstrumentName = station.InstrumentName,
                    AndroidDeviceName = station.AndroidDeviceName,
                    PlcStationNumber = station.PlcStationNumber,
                    ChartTitle = station.ChartTitle,
                    ChartXAxisTitle = station.ChartXAxisTitle,
                    ChartYAxisTitle = station.ChartYAxisTitle,
                    DefaultXMin = station.DefaultXMin,
                    DefaultXMax = station.DefaultXMax,
                    DefaultYMin = station.DefaultYMin,
                    DefaultYMax = station.DefaultYMax,
                    ChartFontSize = station.ChartFontSize,
                    // 模块专属段：有面板时由面板序列化当前编辑值，否则原样带出
                    ModuleSectionJson = station.ModuleSectionJson,
                };

                if (station.SettingsPanel is IStationSettingsPanel panel)
                {
                    config = panel.WriteTo(config);
                }

                return config;
            }).ToList();
        }

        /// <summary>导出为配置列表（供校验/展示与不落盘路径用）</summary>
        public List<StationHardwareConfig> ToConfigs(List<StationHardwareConfig> previousStations)
        {
            StationSettings tmp = new();
            WriteTo(tmp, previousStations);
            return tmp.Stations;
        }
    }
}
