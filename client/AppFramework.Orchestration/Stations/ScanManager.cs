// ============================================================================
//  文件：ScanManager.cs
//  说明：扫码枪运行管理器（DI 单例，替代旧 ScannerService）。多实例管理：
//        订阅统一硬件注册表自动纳管全部扫码枪；按配置维护每枪的取码路由
//        （识别码切换 / 空闲抢占）与工位绑定过滤；条码投递到目标工位上下文
//        （挂起条码 + 空闲时触发 Start），测试中的条码仅挂起不打断。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Module;
using AppFramework.Orchestration.Stations.Models;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 扫码枪运行管理器接口。
    /// </summary>
    public interface IScanManager
    {
        /// <summary>当前纳管的全部扫码枪（只读快照）</summary>
        IReadOnlyList<IScanClient> Clients { get; }

        /// <summary>按名称获取扫码枪客户端（未纳管时返回 null）</summary>
        IScanClient? GetClient(string name);

        /// <summary>
        /// 启动全部自启动扫码枪（AutoStart == true）：幂等兜底连接未连接的枪。
        /// 失败降级记录日志，不抛异常。路由须由装配层先行 <see cref="UpdateRouting"/> 注入（本方法不再自读配置）。
        /// </summary>
        void StartAll();

        /// <summary>断开全部扫码枪（应用退出/释放时调用）。幂等。</summary>
        void StopAll();

        /// <summary>
        /// 更新路由表（识别码映射 / 工位绑定 / 取码模式）：由装配/编排层读取配置生成
        /// <see cref="ScanRoutingTable"/> 后显式推送（启动装配后、保存配置后各一次），
        /// 使本管理器不再感知配置层（G5-5）。
        /// </summary>
        void UpdateRouting(ScanRoutingTable routing);

        /// <summary>扫码枪目标工位变化（识别码扫描 / 点击选择 / 清除；UI 据此刷新工位码选中状态）</summary>
        event EventHandler? TargetChanged;

        /// <summary>自动扫码触发超时（已回退工位至待待机状态，UI 据此提示）</summary>
        event EventHandler<AutoScanTimeoutEventArgs>? AutoScanTimeout;

        /// <summary>扫码枪成功接收序列号（非抢占投递 / 抢占广播后触发，UI 据此弹右下角扫码成功卡片）</summary>
        event EventHandler<ScanCodeReceivedEventArgs>? ScanCodeReceived;

        /// <summary>
        /// 点击选择工位：将绑定该工位的扫码枪目标切换为本工位（等同扫描本工位识别码）。
        /// 未绑定扫码枪返回 false；目标未变化时为幂等成功。
        /// </summary>
        bool SelectStation(string stationName);

        /// <summary>清除本工位绑定扫码枪的目标（仅当目标指向本工位；刷新识别码后调用，对齐旧程序刷新即取消选中）</summary>
        void ClearStationTarget(string stationName);

        /// <summary>本工位是否为绑定扫码枪的当前目标（工位码选中态判断）</summary>
        bool IsStationSelected(string stationName);

        /// <summary>
        /// 标记「本工位本轮序列号已由 UI 手动设置」：仅用于停用自动扫码触发（不挂载周期触发、
        /// 取消已在跑的触发任务），不影响扫码枪取码——手动扣枪扫入的码仍可覆盖手动设置的码。
        /// 标记在工位离开等待扫码态（校验通过/超时回退/清空复位）时自动失效。
        /// </summary>
        void NotifyManualSerialSubmitted(string stationName);

        /// <summary>重连指定扫码枪（断开 → 短延迟 → 连接；失败降级记录日志）</summary>
        Task ReconnectAsync(string name, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 扫码枪运行管理器实现。条码路由规则：
    /// <list type="bullet">
    /// <item>条码命中工位识别码 → 切换该枪目标工位并返回（不投递；绑定枪仅接受其绑定工位的识别码）</item>
    /// <item>点击选择工位（界面操作）等同扫描该工位识别码：切换绑定枪目标；已选中工位显示选中图案防重复扫描</item>
    /// <item>保留格式（&gt;!`...`!&lt;）但未登记的识别码 → 直接丢弃（识别码已刷新失效/配置未同步，不按产品条码投递）</item>
    /// <item>绑定过滤：候选工位 = Stations.Where(ScannerName == 枪名)；候选非空时仅候选可接收</item>
    /// <item>IdentifySwitch：已切换目标优先（须在候选中）→ 单候选直投 → 多候选未切换丢弃</item>
    /// <item>FirstIdle：取候选工位中首个空闲（Wait/Stop）投递（状态机原子取码，防一次扫码多次启动）；
    /// 无空闲候选时回退直投正处于等待扫码态的候选工位（抢占式 + 自动扫码组合下不丢弃条码）</item>
    /// <item>未绑定工位（候选为空）：兼容旧逻辑（识别码切换 + 单工位直投 + 多工位丢弃）</item>
    /// <item>UI 手动设置过序列号、或本轮已收到过码的工位（<see cref="NotifyManualSerialSubmitted"/>）：
    /// 自动扫码触发停用（不挂载、取消已在跑的周期触发），但扫码枪取到的码仍正常投递覆盖；
    /// 工位离开等待扫码态后自动恢复</item>
    /// </list>
    /// </summary>
    public sealed class ScanManager : IScanManager, IDisposable
    {
        /// <summary>重连前断开等待(ms)</summary>
        private const int ReconnectDelayMs = 300;

        private readonly IHardwareRegistry _registry;
        private readonly IStationOrchestrator _orchestrator;
        private readonly object _lock = new();
        private readonly Dictionary<string, IScanClient> _clients = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _identifyCodes = new(StringComparer.Ordinal);                      // 识别码 → 工位名
        private readonly Dictionary<string, string> _stationScannerNames = new(StringComparer.OrdinalIgnoreCase);     // 工位名 → 枪名
        private readonly Dictionary<string, ScanCodeRoutingMode> _routingModes = new(StringComparer.OrdinalIgnoreCase); // 枪名 → 取码模式
        private readonly Dictionary<string, string> _targetStations = new(StringComparer.OrdinalIgnoreCase);          // 枪名 → 目标工位（IdentifySwitch）
        private readonly Dictionary<string, ScanInstanceConfig> _autoScanConfigs = new(StringComparer.OrdinalIgnoreCase); // 枪名 → 自动扫码配置快照（RefreshRouting 重建）
        private readonly Dictionary<string, IStationRuntime> _subscribedStations = new(StringComparer.OrdinalIgnoreCase);     // 工位名 → 已订阅状态机的工位
        private readonly Dictionary<string, CancellationTokenSource> _scanTriggerCts = new(StringComparer.OrdinalIgnoreCase); // 工位名 → 触发任务取消源
        private readonly Dictionary<string, PreemptiveState> _preemptive = new(StringComparer.OrdinalIgnoreCase); // 枪名 → 抢占式扫码共享态（最新码 + 已广播待领取工位）
        private readonly HashSet<string> _serialReadyStations = new(StringComparer.OrdinalIgnoreCase);              // 工位名 → 本轮序列号已就位（手动设置或已收到码），自动扫码触发停用
        private readonly Dictionary<string, DateTime> _awaitingEnteredAtUtc = new(StringComparer.OrdinalIgnoreCase); // 工位名 → 进入等待扫码态的时刻（抢占派码按进入时间 FIFO；锁内读写）
        /// <summary>
        /// 握有同一个委托实例订阅/退订各枪连接状态（方法组每次转换会生成新委托，退订必须同引用）：
        /// 重连成功的枪若碰上工位正等扫码，补挂一次自动触发
        /// </summary>
        private readonly EventHandler<HardwareStateChangedEventArgs> _scannerStateHandler;
        private bool _disposed;

        /// <param name="registry">统一硬件注册表（扫码枪纳管的数据源）</param>
        /// <param name="orchestrator">工位编排服务（工位列表与上下文路由表）</param>
        public ScanManager(IHardwareRegistry registry, IStationOrchestrator orchestrator)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
            _scannerStateHandler = OnScannerStateChanged;

            _registry.DeviceAdded += OnDeviceAdded;
            _registry.DeviceRemoved += OnDeviceRemoved;

            // 兜底：本管理器构造晚于设备初始化时，纳管已注册的扫码枪
            foreach (IHardwareDevice device in _registry.Devices)
            {
                OnDeviceAdded(this, device);
            }
        }

        /// <inheritdoc />
        public IReadOnlyList<IScanClient> Clients
        {
            get { lock (_lock) { return [.. _clients.Values]; } }
        }

        /// <inheritdoc />
        public IScanClient? GetClient(string name)
        {
            lock (_lock)
            {
                return _clients.TryGetValue(name, out IScanClient? client) ? client : null;
            }
        }

        /// <inheritdoc />
        public void StartAll()
        {
            List<IScanClient> pending;
            lock (_lock)
            {
                pending = _clients.Values
                    .Where(c => c.AutoStart && c.State != HardwareConnectionState.Connected)
                    .ToList();
            }

            foreach (IScanClient client in pending)
            {
                _ = ConnectSilentlyAsync(client);
            }
        }

        /// <inheritdoc />
        public void StopAll()
        {
            List<IScanClient> clients;
            lock (_lock)
            {
                clients = [.. _clients.Values];
                CancelAllScanTriggersLocked();
            }

            foreach (IScanClient client in clients)
            {
                try
                {
                    client.DisconnectAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"扫码枪 {client.Name} 断开失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
                }
            }
        }

        /// <inheritdoc />
        public void UpdateRouting(ScanRoutingTable routing)
        {
            ArgumentNullException.ThrowIfNull(routing);
            IReadOnlyList<IStationRuntime> stations = _orchestrator.StationRuntimes;
            List<IStationRuntime> toSubscribe = [];
            List<IStationRuntime> toUnsubscribe = [];

            lock (_lock)
            {
                _identifyCodes.Clear();
                _stationScannerNames.Clear();
                _routingModes.Clear();
                _autoScanConfigs.Clear();
                _preemptive.Clear();
                _awaitingEnteredAtUtc.Clear();

                // 工位识别码与扫码枪绑定（按工位名称匹配路由表项：工位列表来自并发字典枚举，
                // 顺序与配置列表不保证一致，不能按索引对位）
                foreach (IStationRuntime station in stations)
                {
                    if (!routing.Stations.TryGetValue(station.StationName, out StationRoute? route))
                    {
                        AppLogger.Warn($"工位 {station.StationName} 未找到匹配的硬件配置项，跳过识别码与扫码枪绑定", "Scanner", category: LogCategory.Config);
                        continue;
                    }

                    string identifyCode = route.IdentifyCode;
                    if (!string.IsNullOrWhiteSpace(identifyCode))
                    {
                        _identifyCodes[identifyCode] = station.StationName;
                    }

                    string scannerName = route.ScannerName;
                    if (!string.IsNullOrWhiteSpace(scannerName))
                    {
                        _stationScannerNames[station.StationName] = scannerName;
                    }
                }

                // 每枪取码模式与自动扫码配置快照（装配层已按枪名收敛）
                foreach (KeyValuePair<string, ScanCodeRoutingMode> pair in routing.ScannerRoutingModes)
                {
                    _routingModes[pair.Key] = pair.Value;
                }
                foreach (KeyValuePair<string, ScanInstanceConfig> pair in routing.ScannerAutoScanConfigs)
                {
                    _autoScanConfigs[pair.Key] = pair.Value;
                }

                // 启动信号驱动自动扫码的工位开关（如右边刷）：按绑定枪的自动扫码配置写入，
                // 工位据此决定 PLC 启动信号到来且本地无码时是否进入等待扫码态
                foreach (IStationRuntime station in stations)
                {
                    if (station is not IStartSignalAutoScan target)
                    {
                        continue;
                    }

                    target.AutoScanOnStart =
                        _stationScannerNames.TryGetValue(station.StationName, out string? boundScanner) &&
                        _autoScanConfigs.TryGetValue(boundScanner, out ScanInstanceConfig? autoScanConfig) &&
                        autoScanConfig.AutoScan &&
                        !string.IsNullOrWhiteSpace(autoScanConfig.AutoScanCommand);
                }

                // 差量订阅工位状态机（自动扫码触发调度依据；配置热重启/工位列表不变时不重复退订）
                foreach (IStationRuntime station in stations)
                {
                    if (!_subscribedStations.ContainsKey(station.StationName))
                    {
                        _subscribedStations[station.StationName] = station;
                        toSubscribe.Add(station);
                    }
                }
                foreach (string subscribed in _subscribedStations.Keys.ToList())
                {
                    if (!stations.Any(s => string.Equals(s.StationName, subscribed, StringComparison.OrdinalIgnoreCase)))
                    {
                        toUnsubscribe.Add(_subscribedStations[subscribed]);
                        _subscribedStations.Remove(subscribed);
                        _serialReadyStations.Remove(subscribed);
                        CancelScanTriggerLocked(subscribed);
                    }
                }
            }

            foreach (IStationRuntime station in toUnsubscribe)
            {
                station.StateMachine.StateChanged -= OnStationStateChanged;
            }
            foreach (IStationRuntime station in toSubscribe)
            {
                station.StateMachine.StateChanged += OnStationStateChanged;
            }

            // 超时时间统一：配置装载/保存点就把两侧计时器对成同一个时间（不得晚于本轮校验进入时机）
            ApplyAlignedScanTimeouts();

            // 路由重建后工位码区域/选中状态可能变化：通知 UI 重算
            RaiseTargetChanged();
        }

        /// <summary>
        /// 超时时间统一：开自动扫码（且绑定了枪）的工位，其序列号校验等待超时
        /// （<see cref="IStationRuntime.ScanTimeoutMs"/>）对齐为该枪的自动扫码触发超时
        /// （<see cref="ScanInstanceConfig.ScanTriggerTimeoutMs"/>）。
        /// 改前两处各自配值（枪侧触发任务到点回退待机、工位侧驻留校验到点触发 BarcodeInvalid），
        /// 数值担心“谁先到谁说了算”的错配；对齐后同一个时间源，到点动作一致。
        /// 未开自动扫码的工位不干预（保存配置时 AutoScan 已被 UI 按插件能力强制为 false，
        /// 此时枪侧超时对现场无意义，工位侧维持不限时由操作员控制节奏）。
        /// </summary>
        private void ApplyAlignedScanTimeouts()
        {
            // 锁内只摘绑定关系，锁外解析运行时（避免与编排服务互相持锁）
            List<(string StationName, ScanInstanceConfig Config)> bindings;
            lock (_lock)
            {
                bindings = [];
                foreach (KeyValuePair<string, string> pair in _stationScannerNames)
                {
                    if (_autoScanConfigs.TryGetValue(pair.Value, out ScanInstanceConfig? config) &&
                        config.AutoScan && !string.IsNullOrWhiteSpace(config.AutoScanCommand))
                    {
                        bindings.Add((pair.Key, config));
                    }
                }
            }

            int aligned = 0;
            int timeoutMs = 0;
            foreach ((string stationName, ScanInstanceConfig config) in bindings)
            {
                IStationRuntime? runtime = _orchestrator.GetStationRuntime(stationName);
                if (runtime is null || runtime.ScanTimeoutMs == config.ScanTriggerTimeoutMs)
                {
                    continue;
                }

                runtime.ScanTimeoutMs = config.ScanTriggerTimeoutMs;
                aligned++;
                timeoutMs = config.ScanTriggerTimeoutMs;
            }

            if (aligned > 0)
            {
                AppLogger.Info($"扫码超时已对齐枪侧触发超时（{aligned} 个工位，{timeoutMs} ms，0 = 不限时）", "Scanner", category: LogCategory.Device);
            }
        }

        /// <inheritdoc />
        public event EventHandler? TargetChanged;

        /// <inheritdoc />
        public event EventHandler<AutoScanTimeoutEventArgs>? AutoScanTimeout;

        /// <inheritdoc />
        public event EventHandler<ScanCodeReceivedEventArgs>? ScanCodeReceived;

        /// <inheritdoc />
        public bool SelectStation(string stationName)
        {
            bool selectable;
            bool changed = false;
            lock (_lock)
            {
                selectable = _stationScannerNames.TryGetValue(stationName, out string? scannerName);
                if (selectable &&
                    (!_targetStations.TryGetValue(scannerName!, out string? current) ||
                     !string.Equals(current, stationName, StringComparison.OrdinalIgnoreCase)))
                {
                    _targetStations[scannerName!] = stationName;
                    changed = true;
                }
            }

            if (changed)
            {
                AppLogger.Info($"点击选择工位：{stationName}（绑定扫码枪目标已切换）", "Scanner", category: LogCategory.UserAction);
                RaiseTargetChanged();
            }

            return selectable;
        }

        /// <inheritdoc />
        public void ClearStationTarget(string stationName)
        {
            bool changed = false;
            lock (_lock)
            {
                if (_stationScannerNames.TryGetValue(stationName, out string? scannerName) &&
                    _targetStations.TryGetValue(scannerName, out string? current) &&
                    string.Equals(current, stationName, StringComparison.OrdinalIgnoreCase))
                {
                    _targetStations.Remove(scannerName);
                    changed = true;
                }
            }

            if (changed)
            {
                AppLogger.Info($"工位 {stationName} 识别码刷新后清除扫码枪选中状态", "Scanner", category: LogCategory.Device);
                RaiseTargetChanged();
            }
        }

        /// <inheritdoc />
        public bool IsStationSelected(string stationName)
        {
            lock (_lock)
            {
                return _stationScannerNames.TryGetValue(stationName, out string? scannerName)
                    && _targetStations.TryGetValue(scannerName, out string? target)
                    && string.Equals(target, stationName, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <inheritdoc />
        public void NotifyManualSerialSubmitted(string stationName)
        {
            SuspendAutoScan(stationName);
            AppLogger.Info($"工位 {stationName} 本轮序列号由手动设置，自动扫码触发已停用（扫码枪取码仍可覆盖）", "Scanner", category: LogCategory.Device);
        }

        /// <summary>
        /// 标记「本工位本轮序列号已就位」并停掉周期触发任务：UI 手动设置、以及已收到扫码结果两种来源都走本方法。
        /// 仅停用自动触发，不拦截后续投递（手动扣枪扫码仍可覆盖）；标记在工位离开等待扫码态时由状态变化路径清除。
        /// </summary>
        private void SuspendAutoScan(string stationName)
        {
            lock (_lock)
            {
                _serialReadyStations.Add(stationName);

                // 本轮不再需要自动触发：扫到码即停，没扫到码才持续周期触发
                CancelScanTriggerLocked(stationName);
            }
        }

        /// <summary>触发目标工位变化通知（逐订阅者隔离异常，避免单点故障中断其余刷新）</summary>
        private void RaiseTargetChanged()
        {
            EventHandler? handler = TargetChanged;
            if (handler is null)
            {
                return;
            }

            foreach (EventHandler subscriber in handler.GetInvocationList().Cast<EventHandler>())
            {
                try
                {
                    subscriber(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"扫码枪目标变化通知订阅者失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
                }
            }
        }

        /// <summary>
        /// 触发超时提示事件（逐订阅者隔离异常，照搬 RaiseTargetChanged 模式）。
        /// </summary>
        private void RaiseAutoScanTimeout(string stationName)
        {
            EventHandler<AutoScanTimeoutEventArgs>? handler = AutoScanTimeout;
            if (handler is null)
            {
                return;
            }

            foreach (EventHandler<AutoScanTimeoutEventArgs> subscriber in handler.GetInvocationList().Cast<EventHandler<AutoScanTimeoutEventArgs>>())
            {
                try
                {
                    subscriber(this, new AutoScanTimeoutEventArgs { StationName = stationName });
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"自动扫码超时通知订阅者失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
                }
            }
        }

        /// <inheritdoc />
        public async Task ReconnectAsync(string name, CancellationToken cancellationToken = default)
        {
            IScanClient? client = GetClient(name);
            if (client is null)
            {
                return;
            }

            await client.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(ReconnectDelayMs, cancellationToken).ConfigureAwait(false);
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            StopAll();
            _registry.DeviceAdded -= OnDeviceAdded;
            _registry.DeviceRemoved -= OnDeviceRemoved;

            lock (_lock)
            {
                foreach (IScanClient client in _clients.Values)
                {
                    client.DataReceived -= OnClientDataReceived;
                    client.StateChanged -= _scannerStateHandler;
                }
                _clients.Clear();
            }

            foreach (IStationRuntime station in _subscribedStations.Values)
            {
                station.StateMachine.StateChanged -= OnStationStateChanged;
            }
            lock (_lock)
            {
                _subscribedStations.Clear();
                _awaitingEnteredAtUtc.Clear();
            }
        }

        /// <summary>
        /// 工位状态机变化（状态机线程触发）：进入 SequenceCheck 且绑定枪支持自动扫码时
        /// 启动周期触发任务；离开 SequenceCheck（扫码成功/超时回退等任意路径）取消任务。
        /// </summary>
        private void OnStationStateChanged(object? sender, string stateName)
        {
            try
            {
                if (sender is not IStateMachine stateMachine)
                {
                    return;
                }

                IStationRuntime? station;
                lock (_lock)
                {
                    station = _subscribedStations.Values.FirstOrDefault(s =>
                        ReferenceEquals(s.StateMachine, stateMachine));
                }
                if (station is null)
                {
                    return;
                }

                IStationRuntime? runtime = _orchestrator.GetStationRuntime(station.StationName);
                if (runtime is null)
                {
                    return;
                }

                if (!runtime.IsScanAwaitingState(stateName))
                {
                    lock (_lock)
                    {
                        // 离开等待扫码态（校验通过/超时回退/清空复位）：本轮“序列号已就位”标记失效，下一轮自动扫码恢复正常
                        _serialReadyStations.Remove(station.StationName);
                        // 退出抢占派码 FIFO 队列：离开等待扫码态即撤销进入时刻
                        _awaitingEnteredAtUtc.Remove(station.StationName);
                        CancelScanTriggerLocked(station.StationName);
                    }
                    return;
                }

                // 进入序列号校验：记录进入时刻（抢占派码按进入时间 FIFO）——同一停留期重复事件不覆盖，保留最早进入时刻
                lock (_lock)
                {
                    if (!_awaitingEnteredAtUtc.ContainsKey(station.StationName))
                    {
                        _awaitingEnteredAtUtc[station.StationName] = DateTime.UtcNow;
                    }
                }

                // 进入序列号校验：按绑定枪的能力/开关/指令/连接态多重闸尝试挂自动触发
                TryArmAutoScanTrigger(station.StationName);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"自动扫码状态调度失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>
        /// 按工位名尝试挂载自动扫码触发任务：解析该工位绑定枪的能力/开关/指令/连接态多重闸，
        /// 任一闸不过则静默返回。由「工位进入等待扫码态」与「绑定枪重连成功」两条路径共用。
        /// </summary>
        private void TryArmAutoScanTrigger(string stationName)
        {
            IScanClient? client;
            ScanInstanceConfig? config;
            lock (_lock)
            {
                // 本轮序列号已就位（手动设置或已收到码）：不发起自动扫码，也没必要继续触发扫码枪
                if (_serialReadyStations.Contains(stationName))
                {
                    return;
                }

                if (!_stationScannerNames.TryGetValue(stationName, out string? scannerName))
                {
                    return;
                }
                _clients.TryGetValue(scannerName, out client);
                _autoScanConfigs.TryGetValue(scannerName, out config);
            }

            if (client is null || config is null ||
                !config.AutoScan || string.IsNullOrWhiteSpace(config.AutoScanCommand) ||
                !client.SupportsAutoScan || client.State != HardwareConnectionState.Connected)
            {
                return;
            }

            StartScanTrigger(stationName, client, config);
        }

        /// <summary>
        /// 扫码枪连接状态变化：重连成功（进入 Connected）时，若某工位正处于等待扫码态且绑定本枪，
        /// 补挂一次自动触发（否则要等下一次状态迁移才恢复，现场表现为“重连后不触发扫码”）。
        /// </summary>
        private void OnScannerStateChanged(object? sender, HardwareStateChangedEventArgs e)
        {
            if (sender is not IScanClient client || e.NewState != HardwareConnectionState.Connected)
            {
                return;
            }

            try
            {
                List<string> boundStations;
                lock (_lock)
                {
                    boundStations = _stationScannerNames
                        .Where(pair => string.Equals(pair.Value, client.Name, StringComparison.OrdinalIgnoreCase))
                        .Select(pair => pair.Key)
                        .ToList();
                }

                foreach (string stationName in boundStations)
                {
                    IStationRuntime? runtime = _orchestrator.GetStationRuntime(stationName);
                    if (runtime is not null && runtime.IsScanAwaitingState(runtime.StateMachine.CurrentState))
                    {
                        AppLogger.Info($"扫码枪 {client.Name} 重连成功且工位 {stationName} 正在等待扫码，补挂自动触发", "Scanner", category: LogCategory.Device);
                        TryArmAutoScanTrigger(stationName);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"扫码枪 {client.Name} 重连补挂自动触发失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>
        /// 启动工位自动扫码触发任务（每工位至多一个；重复进入时先取消旧任务）。<br/>
        /// 收到条码后状态机自行流转，由“离开 SequenceCheck”退订路径取消本任务，
        /// 任务自身只管周期发送与超时回退。</summary>
        private void StartScanTrigger(string stationName, IScanClient client, ScanInstanceConfig config)
        {
            CancellationTokenSource cts;
            lock (_lock)
            {
                CancelScanTriggerLocked(stationName);
                cts = new CancellationTokenSource();
                _scanTriggerCts[stationName] = cts;
            }

            _ = RunScanTriggerAsync(stationName, client, config, cts);
        }

        /// <summary>触发任务主体：立即发送一次，后按间隔重发；超时（若配置）回退工位并提示。
        /// 超时时间由 RefreshRouting 同步到工位侧校验等待超时（ApplyAlignedScanTimeouts），两侧共用一个值。
        /// 取消源生命周期由本任务末尾统一释放（持锁摘除后取消方无法再取得，无竞态）。</summary>
        private async Task RunScanTriggerAsync(string stationName, IScanClient client, ScanInstanceConfig config, CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;
            bool timedOut = false;
            try
            {
                int intervalMs = Math.Max(1, config.ScanTriggerIntervalMs);
                DateTime? deadline = config.ScanTriggerTimeoutMs > 0
                    ? DateTime.UtcNow.AddMilliseconds(config.ScanTriggerTimeoutMs)
                    : null;

                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        client.SendCommand(config.AutoScanCommand);
                    }
                    catch (Exception ex)
                    {
                        // 发送失败不中断周期触发（连接瞬断等由设备层日志暴露），仅记一次调度日志
                        AppLogger.Warn($"工位 {stationName} 自动扫码指令发送失败（{client.Name}）：{ex.Message}", "Scanner", category: LogCategory.Device);
                    }

                    try
                    {
                        await Task.Delay(intervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // 任务被取消（扫码成功/工位退出校验）：正常退出，不走超时回退
                        break;
                    }

                    if (deadline.HasValue && DateTime.UtcNow >= deadline.Value)
                    {
                        timedOut = true;
                        break;
                    }
                }

                if (!timedOut)
                {
                    return;
                }

                // 超时：回退工位（BarcodeInvalid 既有转换回 Wait；若已被条码消费则无效转换由状态机容错）
                AppLogger.Warn($"工位 {stationName} 自动扫码触发超时（{client.Name}），回退待机", "Scanner", category: LogCategory.Device);
                try
                {
                    IStationRuntime? runtime = _orchestrator.GetStationRuntime(stationName);
                    if (runtime is not null)
                    {
                        await runtime.NotifyScanCheckTimeoutAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"工位 {stationName} 自动扫码超时回退失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
                }
                RaiseAutoScanTimeout(stationName);
            }
            finally
            {
                cts.Dispose();
            }
        }

        /// <summary>取消指定工位触发任务（调用方持 _lock；取消源由任务自身 finally 释放）</summary>
        private void CancelScanTriggerLocked(string stationName)
        {
            if (_scanTriggerCts.TryGetValue(stationName, out CancellationTokenSource? cts))
            {
                _scanTriggerCts.Remove(stationName);
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 任务尾部与取消竞态时可能已释放：忽略
                }
            }
        }

        /// <summary>取消全部触发任务（调用方持 _lock；StopAll 路径）</summary>
        private void CancelAllScanTriggersLocked()
        {
            foreach (string stationName in _scanTriggerCts.Keys.ToList())
            {
                CancelScanTriggerLocked(stationName);
            }
        }

        /// <summary>静默连接（IO 失败降级记录日志）</summary>
        private static async Task ConnectSilentlyAsync(IScanClient client)
        {
            try
            {
                if (!await client.ConnectAsync().ConfigureAwait(false))
                {
                    AppLogger.Warn($"扫码枪 {client.Name} 启动连接失败（可在设备主页手动连接）", "Scanner", category: LogCategory.Device);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"扫码枪 {client.Name} 启动连接异常：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>注册表设备新增：扫码枪自动纳管并订阅数据事件</summary>
        private void OnDeviceAdded(object? sender, IHardwareDevice device)
        {
            if (device is not IScanClient client)
            {
                return;
            }

            lock (_lock)
            {
                if (_clients.ContainsKey(client.Name))
                {
                    return;
                }
                _clients[client.Name] = client;
            }
            client.DataReceived += OnClientDataReceived;
            client.StateChanged += _scannerStateHandler;
        }

        /// <summary>注册表设备移除：退订数据事件并移除纳管（断开由调用方负责）</summary>
        private void OnDeviceRemoved(object? sender, IHardwareDevice device)
        {
            if (device is not IScanClient client)
            {
                return;
            }

            client.DataReceived -= OnClientDataReceived;
            client.StateChanged -= _scannerStateHandler;
            lock (_lock)
            {
                _clients.Remove(client.Name);
                _targetStations.Remove(client.Name);

                // 被移除枪若有工位正在触发自动扫码，取消对应任务（配置重建后按新枪生效）
                foreach (string stationName in _stationScannerNames
                             .Where(pair => string.Equals(pair.Value, client.Name, StringComparison.OrdinalIgnoreCase))
                             .Select(pair => pair.Key)
                             .ToList())
                {
                    CancelScanTriggerLocked(stationName);
                }
            }
        }

        /// <summary>条码路由：识别码切换 → 解析目标工位（绑定过滤/取码模式）→ 投递</summary>
        private void OnClientDataReceived(object? sender, ScanDataReceivedEventArgs e)
        {
            if (sender is not IScanClient client)
            {
                return;
            }

            try
            {
                // 条码清洗双保险（设备基类已清洗）
                string barcode = e.Barcode;
                if (barcode.Length == 0 || barcode.Equals("NoRead", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                // 工位识别码：切换该枪目标工位后返回（本身不作为产品序列号投递）
                string? identifyStation;
                lock (_lock)
                {
                    _identifyCodes.TryGetValue(barcode, out identifyStation);
                }
                if (identifyStation is not null)
                {
                    HandleIdentifyCode(client, identifyStation, barcode);
                    return;
                }

                // 保留格式但未登记的识别码（已刷新失效/配置未同步）：直接丢弃，避免误投递为产品条码
                if (StationIdentifyCode.MatchesFormat(barcode))
                {
                    AppLogger.Warn($"扫码枪 {client.Name} 收到未登记的工位识别码 [{barcode}]，已忽略", "Scanner", category: LogCategory.Device);
                    return;
                }

                // 快照路由数据（锁外解析目标，避免长时间持锁）
                ScanCodeRoutingMode mode;
                string? switchedTarget;
                List<string> candidateNames = [];
                lock (_lock)
                {
                    _routingModes.TryGetValue(client.Name, out mode);
                    _targetStations.TryGetValue(client.Name, out switchedTarget);
                    foreach (KeyValuePair<string, string> pair in _stationScannerNames)
                    {
                        if (string.Equals(pair.Value, client.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            candidateNames.Add(pair.Key);
                        }
                    }
                }

                IReadOnlyList<IStationRuntime> stations = _orchestrator.StationRuntimes;
                List<IStationRuntime> candidates = [];
                foreach (string candidateName in candidateNames)
                {
                    IStationRuntime? candidate = stations.FirstOrDefault(s =>
                        string.Equals(s.StationName, candidateName, StringComparison.OrdinalIgnoreCase));
                    if (candidate is not null)
                    {
                        candidates.Add(candidate);
                    }
                }

                // 抢占式（FirstIdle 且本枪有绑定候选工位）：向全部空闲候选广播扫码完成信号(ScanFlag=1)，
                // 由 PLC 选工位（采集信号 11/1）领取共享池最新码；工位留待机等 PLC 选，不在此发起 Start。
                if (mode == ScanCodeRoutingMode.FirstIdle && candidates.Count > 0)
                {
                    _ = BroadcastPreemptiveScanAsync(client.Name, barcode, candidates);
                    return;
                }

                IStationRuntime? target = ResolveTargetStation(mode, candidates, switchedTarget, stations);
                if (target is null)
                {
                    AppLogger.Warn($"扫码枪 {client.Name} 收到条码 [{barcode}] 但无法确定目标工位（多工位需先扫工位识别码）", "Scanner", category: LogCategory.Device);
                    return;
                }

                // 非抢占（IdentifySwitch / 单候选直投 / 未绑定单工位）：提交序列号，支持重验覆盖旧码（误扫快速恢复）；
                // ScanFlag=1 由校验通过时的 SequenceCheck 统一发出（发起测试即有扫码完成信号）。
                IStationRuntime? runtime = _orchestrator.GetStationRuntime(target.StationName);
                if (runtime is null)
                {
                    return;
                }

                // 扫到码即停：先停用自动触发再投递（没扫到码才会持续周期触发）。
                // 序不能倒：投递可能直接触发 Start 进入等待扫码态，那一条状态变化会先于本行读到标记；
                // 标记只停用自动触发，后续手动扣枪扫码仍可投递并覆盖本码
                SuspendAutoScan(target.StationName);

                _ = runtime.SubmitSerialNumberAsync(barcode);

                RaiseScanCodeReceived(target.StationName, client.Name, barcode);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"扫码枪数据处理失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>
        /// 处理工位识别码条码：绑定枪仅接受其绑定工位的识别码（未绑定枪全局可切换），
        /// 通过后切换该枪目标工位（不投递本身）。
        /// </summary>
        private void HandleIdentifyCode(IScanClient client, string identifyStation, string barcode)
        {
            bool allowed;
            bool changed = false;
            lock (_lock)
            {
                bool hasCandidates = _stationScannerNames.Any(pair =>
                    string.Equals(pair.Value, client.Name, StringComparison.OrdinalIgnoreCase));
                allowed = !hasCandidates ||
                    (_stationScannerNames.TryGetValue(identifyStation, out string? boundScanner) &&
                     string.Equals(boundScanner, client.Name, StringComparison.OrdinalIgnoreCase));

                if (allowed &&
                    (!_targetStations.TryGetValue(client.Name, out string? current) ||
                     !string.Equals(current, identifyStation, StringComparison.OrdinalIgnoreCase)))
                {
                    _targetStations[client.Name] = identifyStation;
                    changed = true;
                }
            }

            if (changed)
            {
                AppLogger.Info($"扫码枪 {client.Name} 切换目标工位：{identifyStation}", "Scanner", category: LogCategory.Device);
                RaiseTargetChanged();
            }
            else if (allowed)
            {
                AppLogger.Info($"扫码枪 {client.Name} 目标工位保持：{identifyStation}", "Scanner", category: LogCategory.Device);
            }
            else
            {
                AppLogger.Warn($"扫码枪 {client.Name} 收到非绑定工位识别码 [{barcode}]，已忽略", "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>
        /// 抢占式广播：向绑定本枪且空闲(Wait)的全部候选工位写扫码完成信号(ScanFlag=1)、置待领取态，
        /// 共享池记录最新码（重复扫码覆盖），由 PLC 选工位后经 <see cref="ClaimPreemptiveAsync"/> 领取。
        /// </summary>
        private async Task BroadcastPreemptiveScanAsync(string gunName, string barcode, List<IStationRuntime> candidates)
        {
            try
            {
                // 优先：本枪候选中已有进入序列号校验（等待扫码）态的工位——它们已主动发起本轮、正缺码，
                //   比等 PLC 选的空闲工位更应优先喂码。按「进入等待扫码态」的时间顺序 FIFO 投给最早进入者并启动。
                List<(IStationRuntime Station, IStationRuntime Runtime)> awaiting = CollectAwaitingOrdered(candidates);
                if (awaiting.Count > 0)
                {
                    await DeliverToAwaitingStationAsync(gunName, barcode, awaiting).ConfigureAwait(false);
                    return;
                }

                // 无等待扫码工位：退回抢占广播——向全部空闲(Wait)候选写扫码完成信号(ScanFlag=1)，由 PLC 选工位领取共享池最新码。
                List<IStationRuntime> idleCandidates = candidates
                    .Where(s => _orchestrator.GetStationRuntime(s.StationName)?.IsIdle == true)
                    .ToList();
                if (idleCandidates.Count == 0)
                {
                    // 既无空闲可广播、又无等待扫码工位（均在跑/锁窗）：条码不属于本轮任何候选，丢弃。
                    AppLogger.Warn($"扫码枪 {gunName} 收到条码 [{barcode}]（抢占式）但无空闲工位可广播，且无工位处于等待扫码态，条码丢弃", "Scanner", category: LogCategory.Device);
                    return;
                }

                List<string> signaled = [];
                foreach (IStationRuntime station in idleCandidates)
                {
                    IStationRuntime? runtime = _orchestrator.GetStationRuntime(station.StationName);
                    if (runtime is null)
                    {
                        continue;
                    }

                    string selfName = station.StationName;
                    runtime.AttachPreemptiveClaimSource(new ScanPreemptiveClaimSource(() => ClaimPreemptiveAsync(gunName, selfName)));
                    await runtime.SignalPreemptiveScanAsync().ConfigureAwait(false);
                    signaled.Add(selfName);
                }

                lock (_lock)
                {
                    if (!_preemptive.TryGetValue(gunName, out PreemptiveState? state))
                    {
                        state = new PreemptiveState();
                        _preemptive[gunName] = state;
                    }

                    // 最新码覆盖（允许误扫后重扫覆盖旧码）；领取者集合刷新为当前已广播的空闲工位
                    state.Serial = barcode;
                    state.SignaledStations.Clear();
                    state.SignaledStations.AddRange(signaled);
                }

                AppLogger.Info($"扫码枪 {gunName} 抢占广播扫码完成信号（{signaled.Count} 个空闲工位），条码 [{barcode}]", "Scanner", category: LogCategory.Device);
                // 抢占广播时尚未确定领取工位，StationName 传 null（待 PLC 领取后由工位侧完成校验）
                RaiseScanCodeReceived(null, gunName, barcode);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"扫码枪 {gunName} 抢占广播失败：{ex.Message}", ex, "Scanner", category: LogCategory.Device);
            }
        }

        /// <summary>
        /// 抢占式派码：把条码投给「已进入等待扫码（序列号校验）态」且最早进入的工位（队首），
        /// 走 <see cref="IStationRuntime.SubmitSerialNumberAsync"/> 覆盖挂起条码——该工位驻留轮询随即重新校验并发起本轮测试（即“然后开始”）。
        /// 多个工位同时在等时按进入等待扫码态的时间先后 FIFO：队首领取后离开等待态，后续条码自然轮到下一队首。
        /// </summary>
        private async Task DeliverToAwaitingStationAsync(
            string gunName, string barcode, List<(IStationRuntime Station, IStationRuntime Runtime)> awaitingOrdered)
        {
            if (awaitingOrdered.Count == 0)
            {
                return;
            }

            (IStationRuntime target, IStationRuntime targetRuntime) = awaitingOrdered[0];

            if (awaitingOrdered.Count > 1)
            {
                AppLogger.Info($"扫码枪 {gunName} 条码 [{barcode}]（抢占式）有 {awaitingOrdered.Count} 个工位等待扫码，按进入等待扫码态时间顺序投给 {target.StationName}", "Scanner", category: LogCategory.Device);
            }

            // 与非抢占投递同序：先停用本轮自动触发，再投递（投递可能直接被驻留轮询消费并推进状态）
            SuspendAutoScan(target.StationName);
            await targetRuntime.SubmitSerialNumberAsync(barcode).ConfigureAwait(false);

            AppLogger.Info($"扫码枪 {gunName} 条码 [{barcode}]（抢占式）直投等待扫码工位 {target.StationName}", "Scanner", category: LogCategory.Device);
            RaiseScanCodeReceived(target.StationName, gunName, barcode);
        }

        /// <summary>
        /// 收集候选中处于等待扫码（序列号校验）态的工位，并按「进入等待扫码态」的时刻升序（FIFO）排序。
        /// </summary>
        private List<(IStationRuntime Station, IStationRuntime Runtime)> CollectAwaitingOrdered(List<IStationRuntime> candidates)
        {
            List<(IStationRuntime Station, IStationRuntime Runtime)> awaiting = [];
            foreach (IStationRuntime station in candidates)
            {
                IStationRuntime? runtime = _orchestrator.GetStationRuntime(station.StationName);
                if (runtime is not null && runtime.IsScanAwaitingState(runtime.StateMachine.CurrentState))
                {
                    awaiting.Add((station, runtime));
                }
            }

            return OrderByAwaitingEntry(awaiting, x => GetAwaitingEntryTime(x.Station.StationName));
        }

        /// <summary>读取工位进入等待扫码态的时刻（无记录返回 null，排序时置后）。</summary>
        private DateTime? GetAwaitingEntryTime(string stationName)
        {
            lock (_lock)
            {
                return _awaitingEnteredAtUtc.TryGetValue(stationName, out DateTime t) ? t : null;
            }
        }

        /// <summary>
        /// 按进入时刻升序稳定排序（抢占派码 FIFO 核心，纯函数便于单测）：
        /// 有时刻者按升序在前，无时刻者按原索引顺序排在最后；同刻/同时按原序稳定保序。
        /// </summary>
        internal static List<T> OrderByAwaitingEntry<T>(IReadOnlyList<T> items, Func<T, DateTime?> enteredAtUtc)
        {
            return items
                .Select((item, index) => (item, index, time: enteredAtUtc(item)))
                .OrderBy(x => x.time ?? DateTime.MaxValue)
                .ThenBy(x => x.index)
                .Select(x => x.item)
                .ToList();
        }

        /// <summary>
        /// 抢占领取（由工位 PollIdle 收到 PLC 启动信号 11/1 时回调）：原子取共享池最新码，
        /// 清同枪其余空闲工位扫码完成信号(ScanFlag=0)，并消费本轮共享态（一次扫码仅一个领取者）。
        /// </summary>
        private async Task<string?> ClaimPreemptiveAsync(string gunName, string selfName)
        {
            string? serial;
            List<string> others;
            lock (_lock)
            {
                if (!_preemptive.TryGetValue(gunName, out PreemptiveState? state))
                {
                    return null;
                }

                serial = state.Serial;
                others = state.SignaledStations
                    .Where(n => !string.Equals(n, selfName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                _preemptive.Remove(gunName);
            }

            foreach (string other in others)
            {
                try
                {
                    IStationRuntime? runtime = _orchestrator.GetStationRuntime(other);
                    if (runtime is not null)
                    {
                        await runtime.ClearPreemptiveScanAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"清除工位 {other} 抢占扫码信号失败：{ex.Message}", "Scanner", category: LogCategory.Device);
                }
            }

            AppLogger.Info($"工位 {selfName} 抢占领取扫码枪 {gunName} 最新码 [{serial}]，已清其余 {others.Count} 个工位", "Scanner", category: LogCategory.Device);
            return serial;
        }

        /// <summary>触发扫码成功接收事件（UI 桥接右下角成功卡片；调用点均已在清洗通过后）</summary>
        private void RaiseScanCodeReceived(string? stationName, string scannerName, string serial)
        {
            ScanCodeReceived?.Invoke(this, new ScanCodeReceivedEventArgs
            {
                StationName = stationName,
                ScannerName = scannerName,
                Serial = serial,
            });
        }

        /// <summary>把扫码路由的领取闭包适配为 <see cref="IPreemptiveClaimSource"/>（G6-10 / A3b：取代注入到工位的公开可写委托）。</summary>
        private sealed class ScanPreemptiveClaimSource(Func<Task<string?>> claim) : IPreemptiveClaimSource
        {
            public Task<string?> ClaimAsync() => claim();
        }

        /// <summary>抢占式扫码共享态（每枪一份，锁内读写）：最新码 + 已广播待领取的工位名集合。</summary>
        private sealed class PreemptiveState
        {
            /// <summary>共享池最新码（重复扫码覆盖）</summary>
            public string? Serial { get; set; }

            /// <summary>本轮已广播扫码完成信号、待领取的工位名</summary>
            public List<string> SignaledStations { get; } = [];
        }

        /// <summary>
        /// 解析条码目标工位。
        /// 绑定过滤（候选非空）：FirstIdle → 首个空闲（Wait/Stop）候选；
        /// IdentifySwitch → 已切换目标（须为候选）→ 单候选直投 → 多候选未切换丢弃（null）。
        /// 未绑定（候选为空，兼容旧逻辑）：已切换目标 → 全局单工位直投 → 多工位丢弃（null）。
        /// </summary>
        private IStationRuntime? ResolveTargetStation(
            ScanCodeRoutingMode mode,
            List<IStationRuntime> candidates,
            string? switchedTarget,
            IReadOnlyList<IStationRuntime> allStations)
        {
            if (candidates.Count > 0)
            {
                if (mode == ScanCodeRoutingMode.FirstIdle)
                {
                    return candidates.FirstOrDefault(s =>
                        _orchestrator.GetStationRuntime(s.StationName)?.IsIdle == true);
                }

                if (switchedTarget is not null)
                {
                    IStationRuntime? switched = candidates.FirstOrDefault(s =>
                        string.Equals(s.StationName, switchedTarget, StringComparison.OrdinalIgnoreCase));
                    if (switched is not null)
                    {
                        return switched;
                    }
                }

                return candidates.Count == 1 ? candidates[0] : null;
            }

            // 未绑定工位：兼容旧逻辑（识别码切换 + 单工位直投 + 多工位丢弃）
            if (switchedTarget is not null)
            {
                IStationRuntime? switched = allStations.FirstOrDefault(s =>
                    string.Equals(s.StationName, switchedTarget, StringComparison.OrdinalIgnoreCase));
                if (switched is not null)
                {
                    return switched;
                }
            }

            return allStations.Count == 1 ? allStations[0] : null;
        }
    }
}
