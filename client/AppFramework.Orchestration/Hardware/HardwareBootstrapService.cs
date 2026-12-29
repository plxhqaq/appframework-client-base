// ============================================================================
//  文件：HardwareBootstrapService.cs
//  说明：硬件引导服务。统一承接硬件实例的运行时创建与生命周期编排：
//        启动时按硬件配置（五段经聚合门面装配）经插件工厂创建全部设备（注册到各管理器
//        与统一硬件注册表，不连接）→ 连接自启动设备；保存硬件设置后
//        ReloadAsync 做配置差异比对并热应用（新增/删除/修改设备即时生效、
//        自启动设备自动连接），随后刷新扫码枪路由并重绑工位。
//        设备实例从"DI 构建期静态注册"改为"运行时工厂创建"，是热重载的基础。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Hardware.Scan.Plugins;
using AppFramework.Orchestration.Stations;

namespace AppFramework.Orchestration.Hardware
{
    /// <summary>
    /// 硬件热重载结果。
    /// </summary>
    /// <param name="NeedRestart">是否需要重启应用生效（工位数量或名称集合变化）</param>
    /// <param name="Applied">已热应用（新增/删除/修改/自启动变更）的数量</param>
    /// <param name="Failed">未成功热应用的项目（名称 + 原因）</param>
    public sealed record HardwareReloadResult(bool NeedRestart, int Applied, IReadOnlyList<string> Failed);

    /// <summary>
    /// 硬件引导服务接口。应用启动编排与设置页保存热重载的统一入口。
    /// </summary>
    public interface IHardwareBootstrapService
    {
        /// <summary>
        /// 初始化：按硬件配置聚合快照经插件工厂创建全部采集器/PLC/扫码枪/仪器实例
        /// （注册到对应管理器与统一硬件注册表，不建立连接）。幂等。
        /// </summary>
        Task InitializeAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 连接全部自启动设备（AutoStart == true）。顺序：采集器 → PLC → 扫码枪 → 仪器；
        /// 单设备失败记录日志继续，不中断整体流程。
        /// </summary>
        Task ConnectAutoStartDevicesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 热重载：对比当前运行时设备与新配置，增量应用差异
        /// （删除 → 断开并移除；类型/连接参数变化 → 删旧建新（自启动则连接）；
        /// 仅自启动变化 → 只更新开关不断连；新增 → 创建注册（自启动则连接）），
        /// 随后刷新扫码枪路由并重绑工位。
        /// </summary>
        Task<HardwareReloadResult> ReloadAsync(HardwareSettings newSettings, CancellationToken cancellationToken = default);

        /// <summary>
        /// 读取当前硬件配置生成扫码路由表并推送给 <see cref="IScanManager"/>（G5-5）：
        /// 启动装配后与热重载后各调一次。配置读取集中到装配层，ScanManager 不再自读配置。
        /// </summary>
        void PublishScanRouting();
    }

    /// <summary>
    /// 硬件引导服务实现（DI 单例）。线程安全的初始化标记；热重载由设置页单线程调用。
    /// </summary>
    public sealed class HardwareBootstrapService : IHardwareBootstrapService
    {
        private readonly IHardwareRegistry _registry;
        private readonly IScanManager _scanManager;
        private readonly IStationOrchestrator _orchestrator;
        private readonly IConfigManager _configManager;
        private readonly IEnumerable<ICollectorPluginDescriptor> _collectorPlugins;
        private readonly IEnumerable<IPlcPluginDescriptor> _plcPlugins;
        private readonly IEnumerable<IScanPluginDescriptor> _scanPlugins;
        private readonly IEnumerable<IInstrumentPluginDescriptor> _instrumentPlugins;
        private readonly IEnumerable<IServoPressPluginDescriptor> _servoPressPlugins;
        private readonly IEnumerable<IAndroidDevicePluginDescriptor> _androidPlugins;
        private readonly IEnumerable<ICollectorBusCoordinator> _busCoordinators;
        private readonly IServiceProvider _services;

        /// <summary>设备指纹（键 类别:名称 → 类型标识+连接参数指纹），热重载差异比对用</summary>
        private readonly Dictionary<string, string> _fingerprints = new(StringComparer.OrdinalIgnoreCase);
        private bool _initialized;

        /// <param name="registry">统一硬件注册表（实例创建/移除的唯一事实源）</param>
        /// <param name="scanManager">扫码枪运行管理器（数据源纳管）</param>
        /// <param name="orchestrator">工位编排服务（热重载重绑）</param>
        /// <param name="configManager">配置管理器（经硬件配置门面读四段聚合）</param>
        /// <param name="collectorPlugins">采集器插件描述符集合</param>
        /// <param name="plcPlugins">PLC 插件描述符集合</param>
        /// <param name="scanPlugins">扫码枪插件描述符集合</param>
        /// <param name="instrumentPlugins">仪器插件描述符集合</param>
        /// <param name="servoPressPlugins">伺服压机插件描述符集合</param>
        /// <param name="androidPlugins">安卓设备插件描述符集合</param>
        /// <param name="busCoordinators">采集器跨卡总线协调器集合（走总线、须统一启动/重启的采集卡类别）</param>
        /// <param name="services">服务提供者（插件工厂解析基础设施用）</param>
        public HardwareBootstrapService(
            IHardwareRegistry registry,
            IScanManager scanManager,
            IStationOrchestrator orchestrator,
            IConfigManager configManager,
            IEnumerable<ICollectorPluginDescriptor> collectorPlugins,
            IEnumerable<IPlcPluginDescriptor> plcPlugins,
            IEnumerable<IScanPluginDescriptor> scanPlugins,
            IEnumerable<IInstrumentPluginDescriptor> instrumentPlugins,
            IEnumerable<IServoPressPluginDescriptor> servoPressPlugins,
            IEnumerable<IAndroidDevicePluginDescriptor> androidPlugins,
            IEnumerable<ICollectorBusCoordinator> busCoordinators,
            IServiceProvider services)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _scanManager = scanManager ?? throw new ArgumentNullException(nameof(scanManager));
            _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _collectorPlugins = collectorPlugins ?? throw new ArgumentNullException(nameof(collectorPlugins));
            _plcPlugins = plcPlugins ?? throw new ArgumentNullException(nameof(plcPlugins));
            _scanPlugins = scanPlugins ?? throw new ArgumentNullException(nameof(scanPlugins));
            _instrumentPlugins = instrumentPlugins ?? throw new ArgumentNullException(nameof(instrumentPlugins));
            _servoPressPlugins = servoPressPlugins ?? throw new ArgumentNullException(nameof(servoPressPlugins));
            _androidPlugins = androidPlugins ?? throw new ArgumentNullException(nameof(androidPlugins));
            _busCoordinators = busCoordinators ?? throw new ArgumentNullException(nameof(busCoordinators));
            _services = services ?? throw new ArgumentNullException(nameof(services));
        }

        /// <inheritdoc />
        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            if (_initialized)
            {
                return Task.CompletedTask;
            }
            _initialized = true;

            HardwareSettings hardware = _configManager.ReadHardware();
            foreach (DeviceSpec spec in EnumerateSpecs(hardware))
            {
                try
                {
                    CreateDevice(spec);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"硬件 {spec.Name}（{spec.Category}）创建失败：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }
            }

            AppLogger.Info($"硬件初始化完成（{_registry.Devices.Count} 个实例，等待自启动连接）", "Hardware", category: LogCategory.Device);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task ConnectAutoStartDevicesAsync(CancellationToken cancellationToken = default)
        {
            // 顺序：采集器 → PLC → 伺服压机 → 扫码枪 → 仪器（先数据源就绪，再 PLC/压机握手，最后扫码枪/仪器）
            // C4 并行化：同类别内并行，类别间保持顺序
            HardwareCategory[] order =
            [
                HardwareCategory.Collector,
                HardwareCategory.Plc,
                HardwareCategory.ServoPress,
                HardwareCategory.Scanner,
                HardwareCategory.Instrument,
                HardwareCategory.AndroidDevice
            ];

            IReadOnlyList<IHardwareDevice> devices = _registry.Devices;

            // 走总线、须统一启动的采集卡类别：连接前按命中 TypeId 调协调器 EnsureBusReady 一次
            // （幂等；后续各采集器 ConnectAsync 只附着已就绪总线，并行连接安全）
            EnsureBusReadyForAutoStartCollectors(devices);

            foreach (HardwareCategory category in order)
            {
                List<Task> tasks = [];
                foreach (IHardwareDevice device in devices)
                {
                    if (device.Category != category || !device.AutoStart ||
                        device.State == HardwareConnectionState.Connected)
                    {
                        continue;
                    }

                    tasks.Add(ConnectAutoStartDeviceAsync(device, cancellationToken));
                }

                if (tasks.Count > 0)
                {
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
            }
        }

        /// <summary>连接单个自启动设备（异常吞并记日志，不中断同类别其他设备）</summary>
        private static async Task ConnectAutoStartDeviceAsync(IHardwareDevice device, CancellationToken cancellationToken)
        {
            try
            {
                bool connected = await device.ConnectAsync(cancellationToken).ConfigureAwait(false);
                if (!connected)
                {
                    AppLogger.Warn($"硬件 {device.Name} 自启动连接失败（可在设备主页手动连接）", "Hardware", category: LogCategory.Device);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"硬件 {device.Name} 自启动连接异常：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
            }
        }

        /// <inheritdoc />
        public async Task<HardwareReloadResult> ReloadAsync(HardwareSettings newSettings, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(newSettings);

            int applied = 0;
            List<string> failed = [];
            List<DeviceSpec> specs = EnumerateSpecs(newSettings);
            // 本次增删改涉及的采集器 TypeId（走总线的类别须一起重启）
            HashSet<string> touchedCollectorTypeIds = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, DeviceSpec> expected = new(StringComparer.OrdinalIgnoreCase);
            foreach (DeviceSpec spec in specs)
            {
                expected[BuildKey(spec.Category, spec.Name)] = spec;
            }

            // 1) 删除 / 修改 / 自启动开关更新（遍历当前运行时设备快照）
            foreach (IHardwareDevice device in _registry.Devices)
            {
                string key = BuildKey(device.Category, device.Name);
                try
                {
                    if (!expected.TryGetValue(key, out DeviceSpec? spec))
                    {
                        // 配置中已删除 → 断开并移除
                        await RemoveDeviceAsync(device, cancellationToken).ConfigureAwait(false);
                        if (device.Category == HardwareCategory.Collector)
                        {
                            touchedCollectorTypeIds.Add(device.TypeId);
                        }
                        applied++;
                        continue;
                    }

                    if (!string.Equals(device.TypeId, spec.TypeId, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(GetFingerprint(key), spec.Fingerprint, StringComparison.Ordinal))
                    {
                        // 类型或连接参数变化 → 删旧建新（自启动则连接）
                        await RemoveDeviceAsync(device, cancellationToken).ConfigureAwait(false);
                        await CreateAndConnectAsync(spec, cancellationToken).ConfigureAwait(false);
                        if (spec.Category == HardwareCategory.Collector)
                        {
                            touchedCollectorTypeIds.Add(spec.TypeId);
                        }
                        applied++;
                        continue;
                    }

                    if (device.AutoStart != spec.AutoStart ||
                        device.AutoReconnect != spec.AutoReconnect ||
                        device.ReconnectIntervalSeconds != spec.ReconnectIntervalSeconds)
                    {
                        // 仅自启动/自动重连开关变化 → 不断连，只更新属性（重连服务读 live 属性即时生效）
                        device.AutoStart = spec.AutoStart;
                        device.AutoReconnect = spec.AutoReconnect;
                        device.ReconnectIntervalSeconds = spec.ReconnectIntervalSeconds;
                        applied++;
                        AppLogger.Info($"硬件 {device.Name} 自启动/自动重连设置已更新（AutoStart={spec.AutoStart}, AutoReconnect={spec.AutoReconnect}, Interval={spec.ReconnectIntervalSeconds}s）", "Hardware", category: LogCategory.Device);
                    }

                    if (TrySyncServoPressParametersJson(device, spec.Config))
                    {
                        // 仅压机参数段（ParametersJson，含单位/采集/判定等软件侧设置）变化 → 不断连热替换字符串；
                        // ServoPressContext.StationSection 按 JSON 引用失效缓存，下次读取即按新段刷新单位上下文。
                        applied++;
                        AppLogger.Info($"硬件 {device.Name} 压机参数段已热应用（工位设置段随下次读取生效）", "Hardware", category: LogCategory.Device);
                    }
                }
                catch (Exception ex)
                {
                    failed.Add($"{device.Name}（{ex.Message}）");
                    AppLogger.Error($"硬件 {device.Name} 热重载失败：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }
            }

            // 2) 新增（配置存在但运行时不存在）
            foreach (DeviceSpec spec in specs)
            {
                if (_registry.Get(spec.Category, spec.Name) is not null)
                {
                    continue;
                }

                try
                {
                    await CreateAndConnectAsync(spec, cancellationToken).ConfigureAwait(false);
                    if (spec.Category == HardwareCategory.Collector)
                    {
                        touchedCollectorTypeIds.Add(spec.TypeId);
                    }
                    applied++;
                }
                catch (Exception ex)
                {
                    failed.Add($"{spec.Name}（{ex.Message}）");
                    AppLogger.Error($"硬件 {spec.Name} 新增失败：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }
            }

            // 2.5) 采集器增删改 → 走总线的类别须一起重启（停全部定时器 + 重初始化/重启用）
            RestartBusCoordinators(touchedCollectorTypeIds);

            // 3) 扫码枪路由刷新（识别码/工位绑定/取码模式可能变化）
            PublishScanRouting();

            // 4) 工位重绑（通道绑定 / PLC 客户端 / 地址表；数量或名称集合变化 → NeedRestart）
            bool needRestart = false;
            try
            {
                RebindResult rebind = await _orchestrator.RebindAsync(cancellationToken).ConfigureAwait(false);
                needRestart = rebind.NeedRestart;
                applied += rebind.Applied;
                failed.AddRange(rebind.Failed);
            }
            catch (Exception ex)
            {
                needRestart = true;
                AppLogger.Error($"工位重绑失败：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
            }

            AppLogger.Info($"硬件热重载完成（应用 {applied} 项，失败 {failed.Count} 项{(needRestart ? "，工位变更需重启" : string.Empty)}）", "Hardware", category: LogCategory.Device);
            return new HardwareReloadResult(needRestart, applied, failed);
        }

        /// <inheritdoc />
        public void PublishScanRouting()
        {
            _scanManager.UpdateRouting(ScanRoutingTable.From(_configManager.ReadHardware()));
        }

        /// <summary>
        /// 自启动连接前：命中「走总线、须统一启动」的采集卡类别（按待连接设备 TypeId 匹配协调器）
        /// 调 <see cref="ICollectorBusCoordinator.EnsureBusReady"/> 一次（幂等全局初始化/统一启动）。
        /// </summary>
        private void EnsureBusReadyForAutoStartCollectors(IReadOnlyList<IHardwareDevice> devices)
        {
            HashSet<string> typeIds = new(StringComparer.OrdinalIgnoreCase);
            foreach (IHardwareDevice device in devices)
            {
                if (device.Category == HardwareCategory.Collector
                    && device.AutoStart
                    && device.State != HardwareConnectionState.Connected)
                {
                    typeIds.Add(device.TypeId);
                }
            }

            if (typeIds.Count == 0)
            {
                return;
            }

            foreach (ICollectorBusCoordinator coordinator in _busCoordinators)
            {
                if (!typeIds.Contains(coordinator.TypeId))
                {
                    continue;
                }

                try
                {
                    if (!coordinator.EnsureBusReady())
                    {
                        AppLogger.Warn($"采集器总线 {coordinator.TypeId} 未就绪（各采集器连接时降级）", "Hardware", category: LogCategory.Device);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"采集器总线 {coordinator.TypeId} 统一初始化异常：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }
            }
        }

        /// <summary>
        /// 热重载后：对本次增删改涉及的采集卡类别，命中协调器则调 <see cref="ICollectorBusCoordinator.Restart"/>
        /// （满足总线协议「必须一起重启」）。
        /// </summary>
        private void RestartBusCoordinators(HashSet<string> touchedCollectorTypeIds)
        {
            if (touchedCollectorTypeIds.Count == 0)
            {
                return;
            }

            foreach (ICollectorBusCoordinator coordinator in _busCoordinators)
            {
                if (!touchedCollectorTypeIds.Contains(coordinator.TypeId))
                {
                    continue;
                }

                try
                {
                    coordinator.Restart();
                    AppLogger.Info($"采集器总线 {coordinator.TypeId} 已统一重启（配置增删改）", "Hardware", category: LogCategory.Device);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"采集器总线 {coordinator.TypeId} 重启异常：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }
            }
        }

        /// <summary>工厂创建单个设备并注册（不连接）</summary>
        private IHardwareDevice CreateDevice(DeviceSpec spec)
        {
            IHardwareDevice device = spec.Config switch
            {
                CollectorConfig collector => CreateCollectorDevice(collector),
                PlcConnectionConfig plc => CreatePlcDevice(plc),
                ScanInstanceConfig scanner => CreateScannerDevice(scanner),
                InstrumentInstanceConfig instrument => CreateInstrumentDevice(instrument),
                ServoPressInstanceConfig servoPress => CreateServoPressDevice(servoPress),
                AndroidDeviceInstanceConfig android => CreateAndroidDevice(android),
                _ => throw new InvalidOperationException($"不支持的硬件配置类型：{spec.Config.GetType().Name}")
            };

            _fingerprints[BuildKey(device.Category, device.Name)] = spec.Fingerprint;
            return device;
        }

        /// <summary>创建并注册（自启动则连接）：热重载新增/重建路径共用</summary>
        private async Task CreateAndConnectAsync(DeviceSpec spec, CancellationToken cancellationToken)
        {
            IHardwareDevice device = CreateDevice(spec);
            if (spec.AutoStart && device.State != HardwareConnectionState.Connected)
            {
                bool connected = await device.ConnectAsync(cancellationToken).ConfigureAwait(false);
                if (!connected)
                {
                    AppLogger.Warn($"硬件 {device.Name} 热重载后连接失败（可在设备主页手动连接）", "Hardware", category: LogCategory.Device);
                }
            }
        }

        /// <summary>移除设备：断开 → 管理器移除 → 注册表移除 → 释放（指纹清理）</summary>
        private async Task RemoveDeviceAsync(IHardwareDevice device, CancellationToken cancellationToken)
        {
            try
            {
                await device.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"硬件 {device.Name} 断开失败：{ex.Message}", "Hardware", category: LogCategory.Device);
            }

            // 从注册表移除（唯一事实源；触发 DeviceRemoved，各只读视图随之更新）。移除后设备脱离注册表所有权，
            // 由本方法就地释放（热重载即时回收；与退出时注册表统一逆序释放互斥）。
            _registry.Unregister(device.Category, device.Name);
            _fingerprints.Remove(BuildKey(device.Category, device.Name));

            try
            {
                device.Dispose();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"硬件 {device.Name} 释放失败：{ex.Message}", "Hardware", category: LogCategory.Device);
            }

            AppLogger.Info($"硬件 {device.Name}（{device.Category}）已移除", "Hardware", category: LogCategory.Device);
        }

        /// <summary>工厂创建采集器：注册到统一注册表（唯一事实源；G5-2）——失败则就地释放回滚</summary>
        private IDataCollector CreateCollectorDevice(CollectorConfig config)
        {
            ICollectorPluginDescriptor descriptor = FindCollectorDescriptor(config.TypeId)
                ?? throw new InvalidOperationException($"采集器类型 {config.TypeId} 未挂接插件描述符");

            IDataCollector collector = descriptor.CreateCollector(_services, config);
            collector.AutoStart = config.AutoStart;
            collector.AutoReconnect = config.AutoReconnect;
            collector.ReconnectIntervalSeconds = config.ReconnectIntervalSeconds;
            try
            {
                _registry.Register(collector);
            }
            catch
            {
                collector.Dispose();
                throw;
            }
            return collector;
        }

        /// <summary>工厂创建 PLC：注册到统一注册表（唯一事实源；G5-2）——失败则就地释放回滚</summary>
        private IPlcClient CreatePlcDevice(PlcConnectionConfig config)
        {
            IPlcPluginDescriptor descriptor = FindPlcDescriptor(config.TypeId)
                ?? throw new InvalidOperationException($"PLC 类型 {config.TypeId} 未挂接插件描述符");

            IPlcClient client = descriptor.CreatePlc(_services, config);
            client.AutoStart = config.AutoStart;
            client.AutoReconnect = config.AutoReconnect;
            client.ReconnectIntervalSeconds = config.ReconnectIntervalSeconds;
            try
            {
                _registry.Register(client);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            return client;
        }

        /// <summary>工厂创建扫码枪：仅注册统一注册表（ScanManager 自动纳管）</summary>
        private IScanClient CreateScannerDevice(ScanInstanceConfig config)
        {
            IScanPluginDescriptor descriptor = FindScanDescriptor(config.TypeId)
                ?? throw new InvalidOperationException($"扫码枪类型 {config.TypeId} 未挂接插件描述符");

            IScanClient client = descriptor.CreateScanner(_services, config);
            client.AutoStart = config.AutoStart;
            client.AutoReconnect = config.AutoReconnect;
            client.ReconnectIntervalSeconds = config.ReconnectIntervalSeconds;
            _registry.Register(client);
            return client;
        }

        /// <summary>工厂创建仪器：仅注册统一注册表——失败则就地释放回滚</summary>
        private IInstrumentDevice CreateInstrumentDevice(InstrumentInstanceConfig config)
        {
            IInstrumentPluginDescriptor descriptor = FindInstrumentDescriptor(config.TypeId)
                ?? throw new InvalidOperationException($"仪器类型 {config.TypeId} 未挂接插件描述符");

            IInstrumentDevice instrument = descriptor.CreateInstrument(_services, config);
            instrument.AutoStart = config.AutoStart;
            instrument.AutoReconnect = config.AutoReconnect;
            instrument.ReconnectIntervalSeconds = config.ReconnectIntervalSeconds;
            try
            {
                _registry.Register(instrument);
            }
            catch
            {
                instrument.Dispose();
                throw;
            }
            return instrument;
        }

        /// <summary>工厂创建伺服压机：注册到统一注册表——失败则就地释放回滚</summary>
        private IServoPressDevice CreateServoPressDevice(ServoPressInstanceConfig config)
        {
            IServoPressPluginDescriptor descriptor = FindServoPressDescriptor(config.TypeId)
                ?? throw new InvalidOperationException($"伺服压机类型 {config.TypeId} 未挂接插件描述符");

            IServoPressDevice device = descriptor.CreateServoPress(_services, config);
            device.AutoStart = config.AutoStart;
            device.AutoReconnect = config.AutoReconnect;
            device.ReconnectIntervalSeconds = config.ReconnectIntervalSeconds;
            try
            {
                _registry.Register(device);
            }
            catch
            {
                device.Dispose();
                throw;
            }
            return device;
        }

        private IAndroidDevice CreateAndroidDevice(AndroidDeviceInstanceConfig config)
        {
            IAndroidDevicePluginDescriptor descriptor = FindAndroidDescriptor(config.TypeId)
                ?? throw new InvalidOperationException($"安卓设备类型 {config.TypeId} 未挂接插件描述符");

            IAndroidDevice device = descriptor.CreateAndroidDevice(_services, config);
            device.AutoStart = config.AutoStart;
            device.AutoReconnect = config.AutoReconnect;
            device.ReconnectIntervalSeconds = config.ReconnectIntervalSeconds;
            try
            {
                _registry.Register(device);
            }
            catch
            {
                device.Dispose();
                throw;
            }
            return device;
        }

        /// <summary>
        /// 枚举配置中的全部设备规格（含类型/参数指纹，供差异比对）。
        /// 当前分支未装配插件描述符的类型（配置残留/其它 family 安装包留下的实例）直接跳过：
        /// 裁剪掉的硬件不参与初始化创建，也不再把「未挂接插件描述符」当失败记 Error。
        /// </summary>
        private List<DeviceSpec> EnumerateSpecs(HardwareSettings hardware)
        {
            List<DeviceSpec> specs = [];
            HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase);

            foreach (CollectorConfig config in hardware.Collectors)
            {
                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    AppLogger.Warn("存在名称为空的采集器配置，已跳过", "Hardware", category: LogCategory.Config);
                    continue;
                }
                if (!IsTypeIdAvailable(HardwareCategory.Collector, config.TypeId))
                {
                    LogUnavailableOnce(skipped, HardwareCategory.Collector, config.TypeId);
                    continue;
                }
                specs.Add(new DeviceSpec(
                    HardwareCategory.Collector,
                    config.Name,
                    config.TypeId,
                    BuildSettingsFingerprint(config.TypeId, config.Settings),
                    config.AutoStart,
                    config.AutoReconnect,
                    config.ReconnectIntervalSeconds,
                    config));
            }

            foreach (PlcConnectionConfig config in hardware.Plcs)
            {
                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    AppLogger.Warn("存在名称为空的 PLC 配置，已跳过", "Hardware", category: LogCategory.Config);
                    continue;
                }
                if (!IsTypeIdAvailable(HardwareCategory.Plc, config.TypeId))
                {
                    LogUnavailableOnce(skipped, HardwareCategory.Plc, config.TypeId);
                    continue;
                }
                specs.Add(new DeviceSpec(
                    HardwareCategory.Plc,
                    config.Name,
                    config.TypeId,
                    BuildSettingsFingerprint(config.TypeId, config.Settings),
                    config.AutoStart,
                    config.AutoReconnect,
                    config.ReconnectIntervalSeconds,
                    config));
            }

            foreach (ScanInstanceConfig config in hardware.Scanners)
            {
                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    AppLogger.Warn("存在名称为空的扫码枪配置，已跳过", "Hardware", category: LogCategory.Config);
                    continue;
                }
                if (!IsTypeIdAvailable(HardwareCategory.Scanner, config.TypeId))
                {
                    LogUnavailableOnce(skipped, HardwareCategory.Scanner, config.TypeId);
                    continue;
                }
                specs.Add(new DeviceSpec(
                    HardwareCategory.Scanner,
                    config.Name,
                    config.TypeId,
                    BuildSettingsFingerprint(config.TypeId, config.Settings),
                    config.AutoStart,
                    config.AutoReconnect,
                    config.ReconnectIntervalSeconds,
                    config));
            }

            foreach (InstrumentInstanceConfig config in hardware.Instruments)
            {
                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    AppLogger.Warn("存在名称为空的仪器配置，已跳过", "Hardware", category: LogCategory.Config);
                    continue;
                }
                if (!IsTypeIdAvailable(HardwareCategory.Instrument, config.TypeId))
                {
                    LogUnavailableOnce(skipped, HardwareCategory.Instrument, config.TypeId);
                    continue;
                }
                specs.Add(new DeviceSpec(
                    HardwareCategory.Instrument,
                    config.Name,
                    config.TypeId,
                    BuildSettingsFingerprint(config.TypeId, config.Settings),
                    config.AutoStart,
                    config.AutoReconnect,
                    config.ReconnectIntervalSeconds,
                    config));
            }

            foreach (ServoPressInstanceConfig config in hardware.ServoPresses)
            {
                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    AppLogger.Warn("存在名称为空的伺服压机配置，已跳过", "Hardware", category: LogCategory.Config);
                    continue;
                }
                if (!IsTypeIdAvailable(HardwareCategory.ServoPress, config.TypeId))
                {
                    LogUnavailableOnce(skipped, HardwareCategory.ServoPress, config.TypeId);
                    continue;
                }
                specs.Add(new DeviceSpec(
                    HardwareCategory.ServoPress,
                    config.Name,
                    config.TypeId,
                    BuildSettingsFingerprint(config.TypeId, config.Settings),
                    config.AutoStart,
                    config.AutoReconnect,
                    config.ReconnectIntervalSeconds,
                    config));
            }

            foreach (AndroidDeviceInstanceConfig config in hardware.AndroidDevices)
            {
                if (string.IsNullOrWhiteSpace(config.Name))
                {
                    AppLogger.Warn("存在名称为空的安卓设备配置，已跳过", "Hardware", category: LogCategory.Config);
                    continue;
                }
                if (!IsTypeIdAvailable(HardwareCategory.AndroidDevice, config.TypeId))
                {
                    LogUnavailableOnce(skipped, HardwareCategory.AndroidDevice, config.TypeId);
                    continue;
                }
                specs.Add(new DeviceSpec(
                    HardwareCategory.AndroidDevice,
                    config.Name,
                    config.TypeId,
                    BuildSettingsFingerprint(config.TypeId, config.Settings),
                    config.AutoStart,
                    config.AutoReconnect,
                    config.ReconnectIntervalSeconds,
                    config));
            }

            return specs;
        }

        /// <summary>
        /// 当前装配（安装器编译期裁剪 + 运行期分支裁剪后）是否有该类型标识的插件描述符。
        /// 用「有没有描述符」而非「TypeId 是否在 EnabledHardwareIds」判定：前者与实际创建能力同源，
        /// 能覆盖旧装无侧载、手工改配置等各种残留。
        /// </summary>
        private bool IsTypeIdAvailable(HardwareCategory category, string typeId) => category switch
        {
            HardwareCategory.Collector => FindCollectorDescriptor(typeId) is not null,
            HardwareCategory.Plc => FindPlcDescriptor(typeId) is not null,
            HardwareCategory.Scanner => FindScanDescriptor(typeId) is not null,
            HardwareCategory.Instrument => FindInstrumentDescriptor(typeId) is not null,
            HardwareCategory.ServoPress => FindServoPressDescriptor(typeId) is not null,
            HardwareCategory.AndroidDevice => FindAndroidDescriptor(typeId) is not null,
            _ => false,
        };

        /// <summary>同一「类别 + 类型」只告警一次，避免多条实例配置刷屏。</summary>
        private static void LogUnavailableOnce(HashSet<string> skipped, HardwareCategory category, string typeId)
        {
            if (skipped.Add($"{category}:{typeId}"))
            {
                AppLogger.Warn($"配置中的 {category} 类型「{typeId}」在当前分支未装配插件，已跳过创建", "Hardware", category: LogCategory.Config);
            }
        }

        /// <summary>构建类型+连接参数指纹（键排序，字典顺序无关）</summary>
        private static string BuildSettingsFingerprint(string typeId, IReadOnlyDictionary<string, string>? settings)
        {
            IEnumerable<KeyValuePair<string, string>> ordered = (settings ?? new Dictionary<string, string>())
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase);
            return typeId + "|" + string.Join(";", ordered.Select(pair => $"{pair.Key}={pair.Value}"));
        }

        /// <summary>读取设备指纹（未知返回 null，比对时视为变化 → 重建）</summary>
        private string? GetFingerprint(string key)
            => _fingerprints.TryGetValue(key, out string? fingerprint) ? fingerprint : null;

        /// <summary>
        /// 热重载的「未变更」分支里同步压机参数段：配置与 live 设备的 ParametersJson 内容不同时整体替换
        /// （同内容不重写，避免引用抖动触发无谓的段重载）。指纹只覆盖连接参数（Settings），
        /// 单位等软件侧参数全在 ParametersJson 内，漏同步会导致保存后主页/调试页仍按旧段显示。
        /// </summary>
        internal static bool TrySyncServoPressParametersJson(IHardwareDevice device, object? config)
        {
            if (device is not IServoPressDevice servo || config is not ServoPressInstanceConfig servoConfig)
            {
                return false;
            }

            string incoming = servoConfig.ParametersJson ?? string.Empty;
            if (string.Equals(servo.ParametersJson ?? string.Empty, incoming, StringComparison.Ordinal))
            {
                return false;
            }

            servo.ParametersJson = incoming;
            return true;
        }

        /// <summary>注册表键（与 <see cref="HardwareRegistry"/> 一致）</summary>
        private static string BuildKey(HardwareCategory category, string name) => $"{category}:{name}";

        /// <summary>按类型标识查找采集器插件描述符（忽略大小写）</summary>
        private ICollectorPluginDescriptor? FindCollectorDescriptor(string typeId)
            => _collectorPlugins.FirstOrDefault(p =>
                string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找 PLC 插件描述符（忽略大小写）</summary>
        private IPlcPluginDescriptor? FindPlcDescriptor(string typeId)
            => _plcPlugins.FirstOrDefault(p =>
                string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找扫码枪插件描述符（忽略大小写）</summary>
        private IScanPluginDescriptor? FindScanDescriptor(string typeId)
            => _scanPlugins.FirstOrDefault(p =>
                string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找仪器插件描述符（忽略大小写）</summary>
        private IInstrumentPluginDescriptor? FindInstrumentDescriptor(string typeId)
            => _instrumentPlugins.FirstOrDefault(p =>
                string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找伺服压机插件描述符（忽略大小写）</summary>
        private IServoPressPluginDescriptor? FindServoPressDescriptor(string typeId)
            => _servoPressPlugins.FirstOrDefault(p =>
                string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找安卓设备插件描述符（忽略大小写）</summary>
        private IAndroidDevicePluginDescriptor? FindAndroidDescriptor(string typeId)
            => _androidPlugins.FirstOrDefault(p =>
                string.Equals(p.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>设备规格（配置项投影：类别/名称/类型/指纹/自启动/自动重连 + 原始配置引用）</summary>
        private sealed record DeviceSpec(
            HardwareCategory Category,
            string Name,
            string TypeId,
            string Fingerprint,
            bool AutoStart,
            bool AutoReconnect,
            int ReconnectIntervalSeconds,
            object Config);
    }
}
