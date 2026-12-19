using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Station;
using AppFramework.Service.Station.Models;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 工位编排服务实现。
    /// 装配时序：硬件引导服务创建并连接自启动硬件 → 本服务按配置装配工位
    /// （解析采集器通道绑定/PLC 客户端）→ 启动状态机；停止时序相反。
    /// 单工位初始化/启动失败记录日志并继续，不阻塞其他工位与主程序。
    /// </summary>
    public sealed class StationOrchestrator : IStationOrchestrator, IStationRuntimeProvider
    {
        private const int MaxStationCount = 64;

        /// <summary>启动握手按工位并行的并发上限（C6：与 C2 工位级并发一致；各工位 PLC 客户端独立）</summary>
        private const int HandshakeParallelism = 4;

        private readonly IDataCollectorManager _collectorManager;
        private readonly ITestModuleRegistry _moduleRegistry;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IStationManager _stationManager;
        private readonly IProfileManager _profileManager;
        private readonly IConfigManager _configManager;
        private readonly IPlcManager _plcManager;
        private readonly IHardwareRegistry _hardwareRegistry;
        private readonly StationConfigNormalizer _normalizer;
        private readonly ChannelScalingTableBuilder _scalingBuilder = new();
        private readonly IChannelScalingService _channelScalingService;
        private readonly StationIdentifyCodeStore _identifyCodeStore;
        // G7-7 首子集：四个以 stationName 为键的并行字典（运行时/模块/采集器类型/PLC 工位号）
        // 合并为单一按工位聚合 _bindings（纯内部、行为等价）。
        private readonly Dictionary<string, StationBinding> _bindings = new(StringComparer.Ordinal);
        private int _configuredStationCount;
        /// <summary>上次刷新的换算表条目数：仅用于把「刷新成功」从每次都说降为变化时说</summary>
        private int _lastScalingEntryCount = -1;
        private readonly StandbyPollMonitor _standbyPoll = new();
        private readonly PlcReconnectHandshakeCoordinator _handshake;

        /// <param name="collectorManager">采集器管理器（停止时断开采集器）</param>
        /// <param name="moduleRegistry">测试模块注册表（按 ModuleId 解析描述符创建运行时）</param>
        /// <param name="scopeFactory">作用域工厂（为每个工位创建独立 IServiceScope 承载其运行时服务源，G7-7 选项②）</param>
        /// <param name="stationManager">工位管理器</param>
        /// <param name="profileManager">测试档案管理器</param>
        /// <param name="configManager">配置管理器（经硬件配置门面读四段聚合；回写工位段）</param>
        /// <param name="plcManager">PLC 管理器（热重载重绑时解析客户端）</param>
        /// <param name="hardwareRegistry">统一硬件注册表（热重载后按名称重绑 Android 板卡）</param>
        /// <param name="collectorPlugins">采集器插件描述符集合（解析通道绑定与默认回退）</param>
        /// <param name="channelScalingService">通道换算表服务（派生并刷新运行时换算表）</param>
        public StationOrchestrator(
            IDataCollectorManager collectorManager,
            ITestModuleRegistry moduleRegistry,
            IServiceScopeFactory scopeFactory,
            IStationManager stationManager,
            IProfileManager profileManager,
            IConfigManager configManager,
            IPlcManager plcManager,
            IHardwareRegistry hardwareRegistry,
            IEnumerable<ICollectorPluginDescriptor> collectorPlugins,
            IChannelScalingService channelScalingService)
        {
            _collectorManager = collectorManager ?? throw new ArgumentNullException(nameof(collectorManager));
            _moduleRegistry = moduleRegistry ?? throw new ArgumentNullException(nameof(moduleRegistry));
            _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
            _stationManager = stationManager ?? throw new ArgumentNullException(nameof(stationManager));
            _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _plcManager = plcManager ?? throw new ArgumentNullException(nameof(plcManager));
            _hardwareRegistry = hardwareRegistry ?? throw new ArgumentNullException(nameof(hardwareRegistry));
            // 模块能力参与绑定回退：能力声明「不使用某类硬件」的工位不得回退到首实例
            // （否则切换测试类型后旧模块的残留绑定会被复活，误占其他工位硬件）
            _normalizer = new StationConfigNormalizer(
                collectorPlugins ?? throw new ArgumentNullException(nameof(collectorPlugins)),
                moduleId => _moduleRegistry.ResolveOrDefault(moduleId).Capabilities);
            _channelScalingService = channelScalingService ?? throw new ArgumentNullException(nameof(channelScalingService));
            _identifyCodeStore = new StationIdentifyCodeStore(_configManager);
            _handshake = new PlcReconnectHandshakeCoordinator(_stationManager);
        }

        /// <inheritdoc />
        public IReadOnlyList<IStationRuntime> StationRuntimes => [.. _bindings.Values.Select(b => b.Runtime)];

        /// <inheritdoc />
        public IStationRuntime? GetStationRuntime(string stationName)
            => _bindings.TryGetValue(stationName, out StationBinding? binding) ? binding.Runtime : null;

        /// <inheritdoc />
        IReadOnlyList<IStationRuntime> IStationRuntimeProvider.Runtimes => StationRuntimes;

        /// <inheritdoc />
        IStationRuntime? IStationRuntimeProvider.GetRuntime(string stationName) => GetStationRuntime(stationName);

        /// <inheritdoc />
        void IStationRuntimeProvider.RefreshChannelScaling() => ApplyChannelScaling();

        /// <inheritdoc />
        public ITestModuleDescriptor? GetStationModule(string stationName)
            => _bindings.TryGetValue(stationName, out StationBinding? binding) ? binding.Module : null;

        /// <inheritdoc />
        public int ConfiguredStationCount => _configuredStationCount;

        /// <inheritdoc />
        public event EventHandler? StationsInitialized;

        /// <summary>装配完成事件（<see cref="IStationRuntimeProvider"/> 视图，供模块自有页订阅；与 <see cref="StationsInitialized"/> 同点触发）</summary>
        public event EventHandler? RuntimesInitialized;

        /// <inheritdoc />
        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            HardwareSettings hardware = _configManager.ReadHardware();
            int stationCount = Math.Clamp(hardware.StationCount, 1, MaxStationCount);
            _configuredStationCount = stationCount;

            // 工位识别码就绪（旧程序同款格式 >!`GUID`!<；缺失时生成并持久化，供扫码路由与主页二维码展示）
            _identifyCodeStore.Ensure(hardware, stationCount);

            // 工位列表按数量补齐/截断（仅内存生效，不回写配置文件）
            List<StationHardwareConfig> stationConfigs = _normalizer.NormalizeStationConfigs(hardware, stationCount);

            foreach ((StationHardwareConfig stationConfig, int index) in stationConfigs.Select((s, i) => (s, i + 1)))
            {
                // G7-7 选项②（每工位 IServiceScope · 第二增量：工位状态入 scope）：本工位服务源句柄；
                // 创建后若初始化中途失败（未移交 _bindings），在 catch 中就地释放防泄漏。
                IServiceScope? stationScope = null;
                ServiceProvider? stationStateContainer = null;
                try
                {
                    string stationName = StationConfigNormalizer.ResolveStationName(stationConfig, index);

                    // 档案名原样使用（可为空 = 无档案工位：图表正常显示，仅无测试项判定。
                    // ProfileName 同时作为"上一次选择的档案"记忆：工位页切换档案时回写，
                    // 下次启动自动选中，无默认档案概念）
                    string profileName = stationConfig.ProfileName ?? string.Empty;

                    // 按工位绑定的模块创建运行时（模块能力声明先于绑定解析：不使用采集器/PLC/仪器的模块
                    // 不得回退到首实例，否则切换测试类型后的残留绑定会误占其他工位正在使用的硬件）
                    ITestModuleDescriptor descriptor = _moduleRegistry.ResolveOrDefault(stationConfig.ModuleId);
                    ModuleCapabilities capabilities = descriptor.Capabilities;

                    // 解析通道绑定与 PLC/仪器绑定（空/无效引用按模块能力允许集回退）
                    StationCollectorBinding? binding = _normalizer.BuildBinding(stationConfig, hardware.Collectors, capabilities);
                    string plcName = StationConfigNormalizer.ResolvePlcName(stationConfig, hardware.Plcs, capabilities);
                    // 裁剪分支/配置残留：plcName 非空但运行时未注册该客户端（插件被裁或创建被跳过）时，
                    // 按「无 PLC」装配并告警；否则 StationManager.CreateStation 按名 Get 会抛 KeyNotFoundException，
                    // 使本应无 PLC 的工位装配失败（与 RebindAsync 的 GetOrDefault 降级口径一致）。
                    if (plcName.Length > 0 && _plcManager.GetOrDefault(plcName) is null)
                    {
                        AppLogger.Warn($"工位 {stationName} 引用的 PLC「{plcName}」未注册（当前分支未装配该 PLC 类型），按无 PLC 装配", "Station", category: LogCategory.Device);
                        plcName = string.Empty;
                    }
                    string instrumentName = StationConfigNormalizer.ResolveInstrumentName(stationConfig, hardware.Instruments, capabilities);
                    // Android 设备只认显式名称；空/无效/类型不符均保持未绑定，绝不自动选首台。
                    string androidDeviceName = StationConfigNormalizer.ResolveAndroidDeviceName(stationConfig, hardware.AndroidDevices, capabilities);
                    // 伺服压机绑定：只认本工位声明的实例名（空 = 未绑定，模块运行时回退 PLC 路径）
                    string servoPressName = stationConfig.ServoPressName ?? string.Empty;
                    int plcStationNumber = stationConfig.PlcStationNumber > 0 ? stationConfig.PlcStationNumber : index;

                    // G7-7 选项②（每工位 IServiceScope · 第二增量：工位状态入 scope）——三段式：
                    // ① 先为本工位建一个从根容器派生的 scope（行为与第一增量逐字一致）；
                    // ② 注册段：模块经 ContributeStationServices 声明式贡献「每工位一份」的状态描述符，
                    //    由宿主转写进工位服务集合（G6-7 · A2）。
                    //    （MS DI 无法向已建 scope 追加注册，故必须先收集、后建容器）；
                    // ③ 解析段：服务集合非空则 Build 出本工位的状态容器（只持工位专属服务，
                    //    根单例仍经① 的 scope provider 解析），空则退化为同一 provider（与改造前等价）。
                    stationScope = _scopeFactory.CreateScope();
                    StationRuntimeRequest request = new(
                        stationName,
                        plcStationNumber,
                        profileName,
                        binding,
                        plcName,
                        instrumentName,
                        servoPressName.Length > 0 ? servoPressName : null,
                        androidDeviceName.Length > 0 ? androidDeviceName : null)
                    {
                        RootServices = stationScope.ServiceProvider,
                        // 模块专属工位段原样带入，供上下文解析子站地址/重测次数等
                        ModuleSectionJson = stationConfig.ModuleSectionJson
                    };
                    IServiceCollection stationServices = new ServiceCollection();
                    foreach (ServiceDescriptor stationDescriptor in descriptor.ContributeStationServices(request))
                    {
                        stationServices.Add(stationDescriptor);
                    }

                    if (stationServices.Count > 0)
                    {
                        // 工位状态容器：只持本工位专属服务（根单例仍由 stationScope 的 provider 提供）
                        stationStateContainer = stationServices.BuildServiceProvider();
                    }

                    request.StateServices = stationStateContainer ?? stationScope.ServiceProvider;
                    IStationRuntime runtime = descriptor.CreateStationRuntime(request);
                    _bindings[stationName] = new StationBinding(
                        runtime,
                        descriptor,
                        binding?.CollectorTypeId,
                        stationScope,
                        stationStateContainer);
                    stationScope = null;            // 所有权移交 _bindings，交由 StopAllAsync 统一释放
                    stationStateContainer = null;   // 同上

                    // 装配工位（PLC 客户端按工位绑定，地址按工位号偏移）
                    _stationManager.CreateStation(new StationConfig
                    {
                        StationName = stationName,
                        StateMachineName = stationName,
                        InitialState = "Wait",
                        // plcName 为空 = 现场无任何 PLC 配置（模块不用 PLC 的部署，如绝缘耐压）：
                        // 此时不注册 Main 客户端，否则 StationManager 按空名解析会抛
                        // KeyNotFoundException，使本应无 PLC 的工位装配失败
                        PlcClientNames = plcName.Length == 0
                            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["Main"] = plcName
                            },
                    });

                    string collectorInfo = binding is null
                        ? "未绑定采集器"
                        : $"采集器 {binding.CollectorName}[{string.Join("/", binding.Channels)}]";
                    string instrumentInfo = instrumentName.Length == 0 ? "未绑定仪器" : $"仪器 {instrumentName}";
                    AppLogger.Info(profileName.Length == 0
                        ? $"工位 {stationName} 初始化完成（无档案，{collectorInfo}，PLC {plcName}，{instrumentInfo}）"
                        : $"工位 {stationName} 初始化完成（档案 {profileName}，{collectorInfo}，PLC {plcName}，{instrumentInfo}）", "Station", category: LogCategory.Device);
                }
                catch (Exception ex)
                {
                    // 单工位失败不影响其他工位；已创建但未移交的服务源就地释放，防泄漏
                    DisposeStationScope(stationScope);
                    DisposeStationContainer(stationStateContainer);
                    AppLogger.Error($"工位 {stationConfig.StationName} 初始化失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                }
            }

            // 装配结束通知（即使全部失败也通知，UI 可据此展示空态或降级信息）
            StationsInitialized?.Invoke(this, EventArgs.Empty);
            RuntimesInitialized?.Invoke(this, EventArgs.Empty);

            // 装配完成后派生运行时通道换算表（采集器换算层发布前查表应用）
            ApplyChannelScaling();

            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task StartAllAsync(CancellationToken cancellationToken = default)
        {
            // 硬件连接（含采集器/扫码枪）已由硬件引导服务完成，此处仅剩工位启动：
            // PLC 已连接时 Station.StartAsync 的连接幂等；AutoStart=false 的 PLC
            // 在 Station 内跳过连接，握手失败降级记录日志（见 PushStartupHandshakeAsync）。
            try
            {
                await _stationManager.StartAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位启动失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }

            // PLC 连接完成后执行启动握手：自动模式待机 + 有档案工位下发一次档案参数
            await PushStartupHandshakeAsync(cancellationToken).ConfigureAwait(false);

            // 为各工位 PLC 设备订阅连接状态：启动时未连接的工位，后续重连/热重载接入后自动补启动状态机并重入握手，
            // 使 PLC 重新进入自动待机（启动时硬件连不上不再阻断状态机启动，见 Station.StartAsync）。
            foreach ((string stationName, StationBinding stationBinding) in _bindings)
            {
                _handshake.Hookup(stationName, stationBinding.Runtime);
            }

            // 启动待机轮询（Wait 状态的 PLC 触发通道）
            StartStandbyMonitor();
        }

        /// <summary>
        /// 启动握手（PLC 连接完成后执行）：C6 按工位并行调用运行时生命周期钩子（<c>SemaphoreSlim(HandshakeParallelism)</c> 限流），
        /// 具体握手语义（自动模式待机 + 有档案下发运行参数、PLC 未连接降级）由各模块运行时实现。
        /// 单工位失败由 <see cref="PlcReconnectHandshakeCoordinator.HandshakeAsync"/> 内部捕获并记日志、不影响其他工位。
        /// 并行安全依据：各工位 <see cref="IStationRuntime.PlcClient"/> 为独立 PLC 客户端（不同 TCP 端点、内部自串行），
        /// 且 <c>HandshakeAsync</c> 不触碰协调器的订阅句柄/in-flight 状态（仅 Hookup/RecoverAsync 使用）。
        /// 顺序约束：本方法仍在 <c>_stationManager.StartAllAsync</c>（状态机进 Wait）之后调用——
        /// 握手写的自动模式/采集标志须由已启动的待机轮询消费（跨工位相互独立）。
        /// </summary>
        private async Task PushStartupHandshakeAsync(CancellationToken cancellationToken)
        {
            using var semaphore = new SemaphoreSlim(HandshakeParallelism);
            List<Task> tasks = [];
            foreach (StationBinding stationBinding in _bindings.Values)
            {
                tasks.Add(HandshakeStationAsync(_handshake, stationBinding.Runtime, semaphore, cancellationToken));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
        }

        /// <summary>单工位启动握手（由并发循环调用）：限流获取令牌后委托协调器执行，取消时安静退出。</summary>
        private static async Task HandshakeStationAsync(
            PlcReconnectHandshakeCoordinator handshake,
            IStationRuntime runtime,
            SemaphoreSlim semaphore,
            CancellationToken token)
        {
            try
            {
                await semaphore.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await handshake.HandshakeAsync(runtime, token).ConfigureAwait(false);
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// 单工位编排态聚合（G7-7 首子集）。此前四个以 stationName 为键的并行字典
        /// （运行时/模块描述符/采集器类型/PLC 工位号）合并为单一结构，消除并行字典的一致性维护负担；
        /// 行为与改造前等价，仅内部组织变化。本步已引入每工位 IServiceScope（选项② 灰度地基，行为等价：
        /// 其 ServiceProvider 为运行时服务源、现依赖均为根单例故解析得同实例）；自第二增量起，工位级状态
        /// （如 VirtualPosition 上下文）经模块注册段登记后由该 scope 承载并随工位生命周期释放。
        /// 收尾（G7-7 最后一格·保守定案）：PLC 工位号属死元数据（仅写不读）已删除；采集器类型标识仍被
        /// RebindAsync 用于同类型热重绑判定，故保留。StationViewModel 维持容器托管工厂的构造注入——因上传组装/调度器
        /// 为条件注册的可空依赖、且工位页 VM 的重建/释放属 UI 生命周期（与每工位 scope 的一次建立/停机释放错配），
        /// 用 ActivatorUtilities 从 scope 激活属净退步，遂不采纳。
        /// </summary>
        private sealed class StationBinding
        {
            public StationBinding(
                IStationRuntime runtime,
                ITestModuleDescriptor module,
                string? collectorTypeId,
                IServiceScope scope,
                ServiceProvider? stateContainer)
            {
                Runtime = runtime;
                Module = module;
                CollectorTypeId = collectorTypeId;
                Scope = scope;
                StateContainer = stateContainer;
            }

            /// <summary>工位运行时（状态机/通道数据源/PLC 上下文）</summary>
            public IStationRuntime Runtime { get; }

            /// <summary>工位绑定的测试模块描述符</summary>
            public ITestModuleDescriptor Module { get; }

            /// <summary>采集器类型标识（null = 未绑定采集器）；实时重绑仅同类型内可用</summary>
            public string? CollectorTypeId { get; }

            /// <summary>本工位独立 DI scope（G7-7 选项②）：其 ServiceProvider 为运行时服务源；
            /// 自第二增量起可持有工位级注册（每工位一份的状态，如 VirtualPosition 上下文），
            /// 未登记的模块退化为纯管道（依赖均为根单例、解析得同一实例）；生命周期随工位装配创建、停止时统一释放。</summary>
            public IServiceScope Scope { get; }

            /// <summary>本工位状态容器（仅当模块在注册段登记了工位级服务时非 null）：
            /// 只持本工位专属服务，根单例不从中解析也不由其代管；与 <see cref="Scope"/> 同生命周期。</summary>
            public ServiceProvider? StateContainer { get; }
        }

        /// <summary>
        /// 启动待机轮询任务（对应旧程序 StateStop 的待机功能；新程序由空闲状态承载待机）。
        /// 因框架驻留模型无法在初始状态内阻塞轮询（会挂起启动等待），改由后台任务逐工位调用
        /// <see cref="IStationRuntime.PollIdleAsync"/>（空闲判定、PLC 采集标志读取与事件投递由模块运行时实现）：
        /// 轮询骨架（同一后台 Task + 100ms 间隔 + 相同异常降级）保持不变，时序与改造前一致。
        /// </summary>
        private void StartStandbyMonitor()
        {
            // 捕获运行时快照（工位列表在初始化后固定不变）
            List<IStationRuntime> monitors = [.. _bindings.Values.Select(b => b.Runtime)];
            // G5-6：轮询周期从配置读取（缺省/非法回退 100ms 并钳制 [20,5000]）；后台轮询骨架与守卫见 StandbyPollMonitor
            int pollIntervalMs = StandbyPollMonitor.ClampInterval(
                _configManager.Peek<SoftwareSettings, int>(s => s.StandbyPollIntervalMs));
            _standbyPoll.Start(monitors, pollIntervalMs);
        }

        /// <inheritdoc />
        public async Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            // 退订各工位 PLC 设备握手订阅（防事件泄漏）
            _handshake.DetachAll();

            // 停止待机轮询（若有）
            _standbyPoll.Stop();

            // 先停状态机与硬件，再停采集器
            try
            {
                await _stationManager.StopAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位停止失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }

            try
            {
                await _collectorManager.StopAllAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"采集器停止失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }

            // G7-7 选项②（工位状态入 scope）：停止状态机/采集器后统一释放各工位服务源——
            // 自第二增量起，工位状态容器可持有工位专属服务（如 VirtualPosition 上下文），
            // 释放即状态随工位生命周期一并回收的收敛点（先还状态容器，再还根派生 scope）。
            foreach (StationBinding stationBinding in _bindings.Values)
            {
                DisposeStationContainer(stationBinding.StateContainer);
                DisposeStationScope(stationBinding.Scope);
            }
        }

        /// <summary>
        /// 释放工位服务源（异步释放的兜底降级由 <see cref="IServiceScope"/> 同步 Dispose 承担）；
        /// 工位专属服务入 scope 后，Dispose 可能抛出由释放自身引发的异常，须逐工位隔离，不得中断其余工位清理。
        /// </summary>
        private static void DisposeStationScope(IServiceScope? scope)
        {
            if (scope is null)
            {
                return;
            }

            try
            {
                scope.Dispose();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 scope 释放失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }
        }

        /// <summary>释放工位状态容器（同上逐工位隔离；null = 本工位未携带工位级服务）。</summary>
        private static void DisposeStationContainer(ServiceProvider? container)
        {
            if (container is null)
            {
                return;
            }

            try
            {
                container.Dispose();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位状态容器释放失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }
        }

        /// <inheritdoc />
        public Task<RebindResult> RebindAsync(CancellationToken cancellationToken = default)
        {
            HardwareSettings hardware = _configManager.ReadHardware();
            int stationCount = Math.Clamp(hardware.StationCount, 1, MaxStationCount);
            List<StationHardwareConfig> stationConfigs = _normalizer.NormalizeStationConfigs(hardware, stationCount);

            // 工位数量变化：状态机与工位结构按原数量装配，需重启
            if (stationCount != _configuredStationCount)
            {
                AppLogger.Warn($"工位数量变更（{_configuredStationCount} → {stationCount}），需重启应用后生效", "Station", category: LogCategory.Config);
                return Task.FromResult(new RebindResult(true, 0, []));
            }

            // 工位名称集合变化：状态机已按名称注册，需重启
            List<string> newNames = stationConfigs
                .Select((config, index) => StationConfigNormalizer.ResolveStationName(config, index + 1))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            List<string> currentNames = _bindings.Keys
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            if (!newNames.SequenceEqual(currentNames, StringComparer.Ordinal))
            {
                AppLogger.Warn("工位名称集合变更，需重启应用后生效", "Station", category: LogCategory.Config);
                return Task.FromResult(new RebindResult(true, 0, []));
            }

            // 工位测试类型（模块归属）变化：运行时/状态机/设备调试卡片均按原模块装配，
            // 热重绑只能在同模块内切换采集器/PLC，无法更换模块，故与数量/名称变更同级需重启。
            // （模块 ID 经注册表 ResolveOrDefault 归一，空/未知回退首个模块，与装配时口径一致。）
            if (HasStationModuleChanged(
                    stationConfigs.Select((config, index) =>
                        (StationConfigNormalizer.ResolveStationName(config, index + 1), _moduleRegistry.ResolveOrDefault(config.ModuleId).ModuleId)),
                    name => _bindings.TryGetValue(name, out StationBinding? binding) ? binding.Module.ModuleId : null))
            {
                AppLogger.Warn("工位测试类型（模块归属）变更，需重启应用后生效", "Station", category: LogCategory.Config);
                return Task.FromResult(new RebindResult(true, 0, []));
            }

            int applied = 0;
            List<string> failed = [];

            foreach ((StationHardwareConfig config, int index) in stationConfigs.Select((s, i) => (s, i + 1)))
            {
                try
                {
                    string stationName = StationConfigNormalizer.ResolveStationName(config, index);
                    if (!_bindings.TryGetValue(stationName, out StationBinding? stationBinding))
                    {
                        continue;
                    }
                    IStationRuntime runtime = stationBinding.Runtime;
                    // 能力以当前装配的模块为准（本分支已在上游拦截模块变更，同模块内能力不变）
                    ModuleCapabilities capabilities = stationBinding.Module.Capabilities;

                    // 1) 采集器通道绑定（同类型内实时重绑；跨类型需重启）
                    StationCollectorBinding? binding = _normalizer.BuildBinding(config, hardware.Collectors, capabilities);
                    if (binding is not null)
                    {
                        if (string.Equals(stationBinding.CollectorTypeId, binding.CollectorTypeId, StringComparison.OrdinalIgnoreCase))
                        {
                            runtime.RebindCollector(binding);
                        }
                        else
                        {
                            AppLogger.Warn($"工位 {stationName} 采集器类型变更（{stationBinding.CollectorTypeId ?? "无"} → {binding.CollectorTypeId}），需重启生效，已跳过", "Station", category: LogCategory.Config);
                            failed.Add(string.Format(LanguageManager.Instance["ORB_RebindFailCollectorType"], stationName));
                        }
                    }

                    // 2) PLC 客户端（热插拔更新上下文与工位映射，保留 Station 与状态机实例）
                    string plcName = StationConfigNormalizer.ResolvePlcName(config, hardware.Plcs, capabilities);
                    // 空名 = PLC 清单为空（无 PLC 部署，模块不用 PLC 的工位属正常态）：保留无绑定即可，不计失败。
                    // 非空名才解析客户端，与 InitializeAsync 的解析口径一致（空白名不进入管理器查询）。
                    IPlcClient? plcClient = plcName.Length > 0 ? _plcManager.GetOrDefault(plcName) : null;
                    if (plcClient is null)
                    {
                        // 空名 = PLC 清单为空（无 PLC 部署，模块不用 PLC 的工位属正常态）：保留无绑定即可，不计失败
                        if (plcName.Length > 0)
                        {
                            AppLogger.Warn($"工位 {stationName} 引用的 PLC {plcName} 不存在，保留原绑定", "Station", category: LogCategory.Config);
                            failed.Add(string.Format(LanguageManager.Instance["ORB_RebindFailPlcNotFound"], stationName, plcName));
                        }
                    }
                    else
                    {
                        // PLC 客户端热插拔（地址表随工位号变化重建由运行时内部处理），保留 Station 与状态机实例
                        int plcStationNumber = config.PlcStationNumber > 0 ? config.PlcStationNumber : index;
                        runtime.RebindPlc(plcClient, plcStationNumber);
                        _stationManager.UpdateStationPlcClients(stationName, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["Main"] = plcName
                        });

                        // 重绑换了 PLC 客户端实例：退订旧设备、订阅新设备，确保重连握手挂在当前实例
                        _handshake.Hookup(stationName, runtime);

                        // 热重载时新客户端可能已处于连接态（无 Connected 状态迁移可触发订阅）：
                        // 主动补一次握手，使 PLC 重新进入自动待机（单飞去抖 + 内部异常降级，安全）。
                        if (plcClient.IsConnected)
                        {
                            _ = _handshake.RecoverAsync(stationName, runtime);
                        }
                    }

                    // 3) Android 板卡（热重载可能已重建/移除实例，按当前配置名称重绑）
                    if (runtime is IAndroidBoardBinding androidBinding)
                    {
                        string androidDeviceName = StationConfigNormalizer.ResolveAndroidDeviceName(
                            config, hardware.AndroidDevices, capabilities);
                        IAndroidBoardDevice? android = androidDeviceName.Length > 0
                            ? _hardwareRegistry.Get(HardwareCategory.AndroidDevice, androidDeviceName) as IAndroidBoardDevice
                            : null;
                        androidBinding.RebindAndroidBoardDevice(android);
                    }

                    applied++;
                }
                catch (Exception ex)
                {
                    failed.Add($"{config.StationName}（{ex.Message}）");
                    AppLogger.Error($"工位 {config.StationName} 重绑失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                }
            }

            // 重绑后同步刷新换算表（换算表由工位通道绑定派生）
            ApplyChannelScaling();

            AppLogger.Info($"工位重绑完成（{applied}/{stationConfigs.Count} 个工位，失败 {failed.Count} 项）", "Station", category: LogCategory.Device);
            return Task.FromResult(new RebindResult(false, applied, failed));
        }

        /// <summary>
        /// 判定是否有工位的测试类型（模块归属）发生变更：期望 ModuleId 与当前绑定 ModuleId 不一致即视为需重启。
        /// 供 <see cref="RebindAsync"/> 决策与单元测试复用（纯比较，不触碰运行时/硬件）。
        /// 工位不在当前绑定集（返回 null）时不在此判定——那属数量/名称集合变更，已由上游更早的重启分支拦截。
        /// </summary>
        /// <param name="desiredModules">各工位 (工位名, 期望 ModuleId) 序列（ModuleId 应经注册表 ResolveOrDefault 归一）</param>
        /// <param name="currentModuleIdByStation">按工位名取当前绑定的 ModuleId；未绑定返回 null</param>
        internal static bool HasStationModuleChanged(
            IEnumerable<(string StationName, string ModuleId)> desiredModules,
            Func<string, string?> currentModuleIdByStation)
        {
            ArgumentNullException.ThrowIfNull(desiredModules);
            ArgumentNullException.ThrowIfNull(currentModuleIdByStation);

            foreach ((string stationName, string moduleId) in desiredModules)
            {
                string? current = currentModuleIdByStation(stationName);
                if (current is not null && !string.Equals(current, moduleId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <inheritdoc />
        public void ApplyChannelBindings()
        {
            HardwareSettings hardware = _configManager.ReadHardware();
            int stationCount = Math.Clamp(hardware.StationCount, 1, MaxStationCount);
            List<StationHardwareConfig> stationConfigs = _normalizer.NormalizeStationConfigs(hardware, stationCount);

            int updated = 0;
            foreach ((StationHardwareConfig config, int index) in stationConfigs.Select((s, i) => (s, i + 1)))
            {
                try
                {
                    string stationName = StationConfigNormalizer.ResolveStationName(config, index);
                    if (!_bindings.TryGetValue(stationName, out StationBinding? stationBinding))
                    {
                        // 运行时不存在（未初始化/新增工位）：静默继续，重启后生效
                        continue;
                    }
                    IStationRuntime runtime = stationBinding.Runtime;

                    // 工位测试类型（模块归属）已变更但尚未重启：运行时仍按旧模块装配，
                    // 不能把新配置（可能已按新模块能力清空/改写）套到旧运行时上，否则会误重绑硬件
                    string desiredModuleId = _moduleRegistry.ResolveOrDefault(config.ModuleId).ModuleId;
                    if (!string.Equals(stationBinding.Module.ModuleId, desiredModuleId, StringComparison.Ordinal))
                    {
                        AppLogger.Warn(
                            $"工位 {stationName} 测试类型已变更（{stationBinding.Module.ModuleId} → {desiredModuleId}），需重启生效，已跳过通道重绑",
                            "Station", category: LogCategory.Config);
                        continue;
                    }

                    ModuleCapabilities capabilities = stationBinding.Module.Capabilities;
                    StationCollectorBinding? binding = _normalizer.BuildBinding(config, hardware.Collectors, capabilities);
                    if (binding is null)
                    {
                        continue;
                    }

                    // 跨采集器类型变更：实时重绑不可用，跳过并提示重启
                    if (!string.Equals(stationBinding.CollectorTypeId, binding.CollectorTypeId, StringComparison.OrdinalIgnoreCase))
                    {
                        AppLogger.Warn($"工位 {stationName} 采集器类型变更（{stationBinding.CollectorTypeId ?? "无"} → {binding.CollectorTypeId}），需重启生效，已跳过实时重绑", "Station", category: LogCategory.Config);
                        continue;
                    }

                    runtime.RebindCollector(binding);
                    updated++;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"工位 {config.StationName} 通道重绑失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                }
            }

            AppLogger.Info($"通道绑定已应用（{updated}/{stationConfigs.Count} 个工位）", "Station", category: LogCategory.Device);

            // 重绑后同步刷新换算表（换算表由工位通道绑定派生）
            ApplyChannelScaling();
        }

        /// <inheritdoc />
        public void ApplyChannelScaling()
        {
            HardwareSettings hardware = _configManager.ReadHardware();
            int stationCount = Math.Clamp(hardware.StationCount, 1, MaxStationCount);
            List<StationHardwareConfig> stationConfigs = _normalizer.NormalizeStationConfigs(hardware, stationCount);

            // 只读换算表/清零表：每次取值走作用域回调（仅 GetValue），不交出两个配置本体（K8 强约束）。
            // 派生（去重/冲突告警/条目组装）抽至 ChannelScalingTableBuilder；配置取值仍在此注入，与拆分前逐字一致。
            // 模块变更待重启的工位暂不参与派生：运行时仍是旧模块，新配置的绑定已按新模块能力清空/改写，
            // 强行派生会用回退规则产生错误条目，覆盖真正使用该硬件的工位。
            List<ChannelScalingEntry> entries = _scalingBuilder.Build(
                stationConfigs
                    .Select((config, index) => (Config: config, StationName: StationConfigNormalizer.ResolveStationName(config, index + 1)))
                    .Select(x =>
                    {
                        if (!_bindings.TryGetValue(x.StationName, out StationBinding? stationBinding))
                        {
                            // 未装配工位：按配置模块能力派生（重启后生效）
                            return (x.StationName, Binding: _normalizer.BuildBinding(
                                x.Config, hardware.Collectors, _moduleRegistry.ResolveOrDefault(x.Config.ModuleId).Capabilities));
                        }

                        string desiredModuleId = _moduleRegistry.ResolveOrDefault(x.Config.ModuleId).ModuleId;
                        if (!string.Equals(stationBinding.Module.ModuleId, desiredModuleId, StringComparison.Ordinal))
                        {
                            // 模块变更待重启：排除该工位，不参与派生
                            return (x.StationName, Binding: (StationCollectorBinding?)null);
                        }

                        return (x.StationName, Binding: _normalizer.BuildBinding(
                            x.Config, hardware.Collectors, stationBinding.Module.Capabilities));
                    })
                    .Where(x => x.Binding is not null)
                    .Select(x => (x.StationName, x.Binding!)),
                (stationName, channelId) => (
                    _configManager.Peek<ChannelCoefficientSettings, double>(c => c.GetValue(stationName, channelId)),
                    _configManager.Peek<SoftwareZeroSettings, double>(z => z.GetValue(stationName, channelId))));

            _channelScalingService.ReplaceAll(entries);

            // 刷新在配置重载/工位变更时高频发生，条目数不变则没有新信息（现场单日百余条），降 Debug
            if (entries.Count != _lastScalingEntryCount)
            {
                _lastScalingEntryCount = entries.Count;
                AppLogger.Debug($"通道换算表已刷新（{entries.Count} 个条目）", "Station", category: LogCategory.Config);
            }
        }
    }
}
