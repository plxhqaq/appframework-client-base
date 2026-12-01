using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Module;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 工位配置规范化器（G5-4 拆分自 <see cref="StationOrchestrator"/> 的「配置规范化」职责）。
    /// 纯函数式：仅按 <see cref="HardwareSettings"/> 与采集器插件描述符解析工位列表、通道绑定与 PLC/仪器名，
    /// 不回写配置、不触碰运行时/硬件。独立成类以便单元测试钉住回退规则。
    /// 模块能力声明（<see cref="ModuleCapabilities"/>）参与回退判定：能力声明「不使用某类硬件」的工位
    /// （如绝缘耐压不用采集器/PLC）不得回退到首实例——否则切换测试类型后残留的旧模块绑定会被复活，
    /// 误占其他工位正在使用的硬件并覆盖其通道换算参数。
    /// </summary>
    internal sealed class StationConfigNormalizer
    {
        private readonly IEnumerable<ICollectorPluginDescriptor> _collectorPlugins;
        private readonly Func<string, ModuleCapabilities?>? _capabilitiesResolver;

        /// <param name="collectorPlugins">采集器插件描述符集合（解析通道绑定与默认回退）</param>
        /// <param name="capabilitiesResolver">按 ModuleId 解析模块硬件能力（null = 不做能力过滤，保持旧回退语义）</param>
        public StationConfigNormalizer(
            IEnumerable<ICollectorPluginDescriptor> collectorPlugins,
            Func<string, ModuleCapabilities?>? capabilitiesResolver = null)
        {
            _collectorPlugins = collectorPlugins ?? throw new ArgumentNullException(nameof(collectorPlugins));
            _capabilitiesResolver = capabilitiesResolver;
        }

        /// <summary>
        /// 工位列表补齐/截断至目标数量；补齐项与空/无效引用按默认回退规则生成
        /// （第一个采集器/PLC/仪器 + 描述符默认通道），仅内存生效不回写配置文件。
        /// </summary>
        public List<StationHardwareConfig> NormalizeStationConfigs(HardwareSettings hardware, int count)
        {
            List<StationHardwareConfig> result = new(count);
            for (int i = 1; i <= count; i++)
            {
                StationHardwareConfig config = i <= hardware.Stations.Count
                    ? hardware.Stations[i - 1]
                    : new StationHardwareConfig { StationName = $"Station{i}" };

                FillStationDefaults(config, hardware);
                result.Add(config);
            }
            return result;
        }

        /// <summary>
        /// 补齐工位默认值：采集器/PLC/仪器引用空或无效 → 第一个「模块允许」的实例；数据通道空/无效 → 描述符默认通道。
        /// 模块能力声明不使用某类硬件（允许集为空集）时清空该引用：切换测试类型后残留的旧模块绑定不得被回退规则复活。
        /// </summary>
        private void FillStationDefaults(StationHardwareConfig config, HardwareSettings hardware)
        {
            ModuleCapabilities? capabilities = ResolveCapabilities(config.ModuleId);

            // 采集器 + 数据通道
            if (!UsesCollector(capabilities))
            {
                if (!string.IsNullOrEmpty(config.CollectorName) || config.Channels is { Count: > 0 })
                {
                    AppLogger.Warn(
                        $"工位 {config.StationName} 的模块 {config.ModuleId} 不使用采集器，已清空残留绑定（{config.CollectorName} / {config.Channels?.Count ?? 0} 个通道）",
                        "Station", category: LogCategory.Config);
                }

                config.CollectorName = string.Empty;
                config.Channels = [];
            }
            else
            {
                List<CollectorConfig> collectors = FilterByAllowed(
                    hardware.Collectors, capabilities?.AllowedCollectorTypeIds, c => c.TypeId);
                if (FindCollector(collectors, config.CollectorName) is null)
                {
                    config.CollectorName = collectors.FirstOrDefault()?.Name ?? string.Empty;
                }

                CollectorConfig? collector = FindCollector(collectors, config.CollectorName);
                ICollectorPluginDescriptor? descriptor = collector is null ? null : FindCollectorDescriptor(collector.TypeId);
                if (descriptor is not null)
                {
                    config.Channels = ResolveChannels(config.Channels, descriptor);
                }
            }

            // PLC 引用回退（能力空集 = 不使用 PLC：清空，不回退首实例）
            if (capabilities?.AllowedPlcTypeIds is { Count: 0 })
            {
                config.PlcName = string.Empty;
            }
            else
            {
                List<PlcConnectionConfig> plcs = FilterByAllowed(
                    hardware.Plcs, capabilities?.AllowedPlcTypeIds, p => p.TypeId);
                if (FindPlc(plcs, config.PlcName) is null)
                {
                    config.PlcName = plcs.FirstOrDefault()?.Name ?? string.Empty;
                }
            }

            // 仪器引用回退（能力空集 = 不使用仪器：清空；非空集只在允许类型内回退）
            if (capabilities?.AllowedInstrumentTypeIds is { Count: 0 })
            {
                config.InstrumentName = string.Empty;
            }
            else
            {
                List<InstrumentInstanceConfig> instruments = FilterByAllowed(
                    hardware.Instruments, capabilities?.AllowedInstrumentTypeIds, i => i.TypeId);
                if (FindInstrument(instruments, config.InstrumentName) is null)
                {
                    config.InstrumentName = instruments.FirstOrDefault()?.Name ?? string.Empty;
                }
            }

            // Android 设备引用显式解析：未声明非空白名单、空名、无效名或类型不符均清空，绝不回退首台。
            config.AndroidDeviceName = ResolveAndroidDeviceName(config, hardware.AndroidDevices, capabilities);
        }

        /// <summary>
        /// 解析工位显式绑定的 Android 设备名称：仅当模块声明非空类型白名单时按名称解析允许实例；
        /// 空引用、无效引用、类型变化或名单为空均返回空串，不自动选择首台。
        /// </summary>
        internal static string ResolveAndroidDeviceName(
            StationHardwareConfig config,
            List<AndroidDeviceInstanceConfig> androidDevices,
            ModuleCapabilities? capabilities)
        {
            if (capabilities?.ShowsAndroidDevice != true || string.IsNullOrWhiteSpace(config.AndroidDeviceName))
            {
                return string.Empty;
            }

            return androidDevices.FirstOrDefault(device =>
                string.Equals(device.Name, config.AndroidDeviceName, StringComparison.OrdinalIgnoreCase)
                && capabilities.IsAndroidDeviceTypeAllowed(device.TypeId))?.Name ?? string.Empty;
        }

        /// <summary>解析工位名（与现有命名规则一致，供 Initialize/Apply 共用）</summary>
        internal static string ResolveStationName(StationHardwareConfig config, int index)
            => string.IsNullOrWhiteSpace(config.StationName) ? $"Station{index}" : config.StationName;

        /// <summary>
        /// 构建工位↔采集器通道绑定。回退规则：CollectorName 空/无效 → 第一个采集器；
        /// 数据通道空/无效 → 描述符前 2 个通道（不足按描述符顺序补足）；
        /// 无描述符（未知类型）/通道不足 2 个 → 日志并返回 null。
        /// </summary>
        public StationCollectorBinding? BuildBinding(StationHardwareConfig config, List<CollectorConfig> collectors)
            => BuildBinding(config, collectors, capabilities: null);

        /// <summary>
        /// 构建工位↔采集器通道绑定（按模块能力过滤）。
        /// 模块不使用采集器通道（允许集为空集或未声明通道角色）→ 不建立绑定（返回 null），
        /// 避免切换测试类型后的残留引用被「回退首个采集器」复活；允许集非空时仅在允许类型内回退。
        /// </summary>
        public StationCollectorBinding? BuildBinding(
            StationHardwareConfig config, List<CollectorConfig> collectors, ModuleCapabilities? capabilities)
        {
            if (!UsesCollector(capabilities))
            {
                if (!string.IsNullOrEmpty(config.CollectorName) || config.Channels is { Count: > 0 })
                {
                    AppLogger.Warn(
                        $"工位 {config.StationName} 的模块 {config.ModuleId} 不使用采集器通道，已跳过残留绑定（{config.CollectorName}）",
                        "Station", category: LogCategory.Config);
                }

                return null;
            }

            List<CollectorConfig> candidates = FilterByAllowed(
                collectors, capabilities?.AllowedCollectorTypeIds, c => c.TypeId);
            CollectorConfig? configured = FindCollector(collectors, config.CollectorName);
            CollectorConfig? collector = FindCollector(candidates, config.CollectorName) ?? candidates.FirstOrDefault();
            if (collector is null)
            {
                return null;
            }

            if (configured is not null && !ReferenceEquals(configured, collector))
            {
                AppLogger.Warn(
                    $"工位 {config.StationName} 绑定的采集器 {configured.Name} 类型不被模块 {config.ModuleId} 允许，已回退为 {collector.Name}",
                    "Station", category: LogCategory.Config);
            }

            ICollectorPluginDescriptor? descriptor = FindCollectorDescriptor(collector.TypeId);
            if (descriptor is null)
            {
                AppLogger.Warn($"采集器 {collector.Name} 的类型 {collector.TypeId} 无插件描述符，工位 {config.StationName} 跳过通道绑定", "Station", category: LogCategory.Config);
                return null;
            }

            List<string> channels = ResolveChannels(config.Channels, descriptor);
            if (channels.Count < 2)
            {
                AppLogger.Warn($"采集器类型 {collector.TypeId} 声明通道不足，工位 {config.StationName} 跳过通道绑定", "Station", category: LogCategory.Config);
                return null;
            }

            return new StationCollectorBinding(collector.Name, collector.TypeId, channels);
        }

        /// <summary>解析工位 PLC 客户端名称：有效 PlcName → 第一个 PLC 名 → 空（无 PLC 配置）</summary>
        internal static string ResolvePlcName(StationHardwareConfig config, List<PlcConnectionConfig> plcs)
            => ResolvePlcName(config, plcs, capabilities: null);

        /// <summary>
        /// 解析工位 PLC 客户端名称（按模块能力过滤）：能力空集 = 不使用 PLC → 空串（不回退首实例）；
        /// 允许集非空时只在允许类型内回退。
        /// </summary>
        internal static string ResolvePlcName(
            StationHardwareConfig config, List<PlcConnectionConfig> plcs, ModuleCapabilities? capabilities)
        {
            if (capabilities?.AllowedPlcTypeIds is { Count: 0 })
            {
                return string.Empty;
            }

            List<PlcConnectionConfig> candidates = FilterByAllowed(plcs, capabilities?.AllowedPlcTypeIds, p => p.TypeId);
            return FindPlc(candidates, config.PlcName)?.Name
                   ?? candidates.FirstOrDefault()?.Name
                   ?? string.Empty;
        }

        /// <summary>
        /// 解析工位仪器实例名称：有效 InstrumentName → 第一个仪器名 → 空（无仪器配置）。
        /// 仅做存在性回退；模块能力（允许的仪器类型）由 UI 绑定过滤与运行时双重校验负责。
        /// </summary>
        internal static string ResolveInstrumentName(StationHardwareConfig config, List<InstrumentInstanceConfig> instruments)
            => ResolveInstrumentName(config, instruments, capabilities: null);

        /// <summary>
        /// 解析工位仪器实例名称（按模块能力过滤）：能力空集 = 不使用仪器 → 空串（不回退首实例）；
        /// 允许集非空时只在允许类型内回退（如绝缘耐压只允许 TH9110）。
        /// </summary>
        internal static string ResolveInstrumentName(
            StationHardwareConfig config, List<InstrumentInstanceConfig> instruments, ModuleCapabilities? capabilities)
        {
            if (capabilities?.AllowedInstrumentTypeIds is { Count: 0 })
            {
                return string.Empty;
            }

            List<InstrumentInstanceConfig> candidates = FilterByAllowed(
                instruments, capabilities?.AllowedInstrumentTypeIds, i => i.TypeId);
            return FindInstrument(candidates, config.InstrumentName)?.Name
                   ?? candidates.FirstOrDefault()?.Name
                   ?? string.Empty;
        }

        /// <summary>
        /// 模块是否使用采集器通道（能力未声明时按旧行为视为使用，判定口径见
        /// <see cref="ModuleCapabilities.UsesCollectorChannels"/>）。
        /// </summary>
        private static bool UsesCollector(ModuleCapabilities? capabilities)
            => capabilities is null || capabilities.UsesCollectorChannels;

        /// <summary>按能力允许集过滤实例（允许集 null = 不限制，原样返回）</summary>
        private static List<T> FilterByAllowed<T>(
            List<T> items, IReadOnlySet<string>? allowed, Func<T, string> typeIdSelector)
            => allowed is null ? items : items.Where(item => allowed.Contains(typeIdSelector(item))).ToList();

        /// <summary>按 ModuleId 解析模块硬件能力（未注入解析器时返回 null = 不做能力过滤）</summary>
        private ModuleCapabilities? ResolveCapabilities(string moduleId)
            => _capabilitiesResolver?.Invoke(moduleId);

        /// <summary>按名称查找采集器（忽略大小写；空名返回 null）</summary>
        private static CollectorConfig? FindCollector(IEnumerable<CollectorConfig> collectors, string name)
            => string.IsNullOrWhiteSpace(name)
                ? null
                : collectors.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>按名称查找 PLC 连接（忽略大小写；空名返回 null）</summary>
        private static PlcConnectionConfig? FindPlc(IEnumerable<PlcConnectionConfig> plcs, string name)
            => string.IsNullOrWhiteSpace(name)
                ? null
                : plcs.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>按名称查找仪器实例（忽略大小写；空名返回 null）</summary>
        private static InstrumentInstanceConfig? FindInstrument(IEnumerable<InstrumentInstanceConfig> instruments, string name)
            => string.IsNullOrWhiteSpace(name)
                ? null
                : instruments.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找采集器插件描述符（忽略大小写）</summary>
        private ICollectorPluginDescriptor? FindCollectorDescriptor(string typeId)
            => _collectorPlugins.FirstOrDefault(p =>
                string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 解析工位数据通道列表：规范 Id 化、去重、不足 2 个时按角色补足，并按物理量类别排序
        /// （编码器/角度 → X 主轴，模拟量/扭矩 → Y 力值，规则见 <see cref="StationChannelResolver"/>）；
        /// 描述符本身通道不足 2 个时返回实际数量（由调用方判定跳过绑定）。
        /// </summary>
        internal static List<string> ResolveChannels(List<string>? selected, ICollectorPluginDescriptor descriptor)
        {
            ArgumentNullException.ThrowIfNull(descriptor);
            return StationChannelResolver.Resolve(selected, descriptor.Channels);
        }
    }
}
