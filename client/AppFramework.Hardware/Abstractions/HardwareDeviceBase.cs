namespace AppFramework.Hardware.Abstractions;

using AppFramework.Hardware.Addressing;

/// <summary>
/// 通用硬件设备抽象基类。
/// 提供所有硬件共享的默认实现：
/// <list type="bullet">
/// <item>线程安全连接状态机（lock + volatile）：ConnectAsync/DisconnectAsync 模板，
/// 迁移状态 → 触发事件 → 调用子类 OnConnectCoreAsync/OnDisconnectCoreAsync →
/// 追加日志；<see cref="ConnectedAt"/>/<see cref="LastDisconnectedAt"/> 的会话记账
/// 统一收敛在全部跨态迁移处（模板与 <see cref="SetState"/> 皆计入），
/// 确保子类读写路径自愈重连（不经 ConnectAsync 直接 SetState(Connected)）后
/// 连接时间/运行时间不缺失，且“未连接时为 null”的接口契约恒成立；</item>
/// <item>环形内存日志缓冲（容量 500，超出覆盖最旧条目），仅服务设备主页展示；</item>
/// <item>只读配置快照（<see cref="SetConfigurationSnapshot"/>）；</item>
/// <item>标准 Dispose 模式（子类重写 <see cref="Dispose(bool)"/> 释放硬件资源）。</item>
/// </list>
/// 子类仅需实现 IO 启停核心逻辑（不做状态管理），并在必要时调用
/// <see cref="SetState"/>（运行期错误）与 <see cref="AppendLog"/>（诊断日志）。
/// 设备实例的实际日志落盘由各实现项目调用现有 AppLogger 完成，本缓冲只服务 UI。
/// </summary>
public abstract class HardwareDeviceBase : IHardwareDevice
{
    /// <summary>内存日志缓冲容量（超出后覆盖最旧条目）</summary>
    private const int LogCapacity = 500;

    /// <summary>DataFreshness 判定的数据新鲜度窗口（秒，与采集频率余量匹配）</summary>
    public const double DataFreshnessWindowSeconds = 10;

    private readonly object _stateLock = new();
    private readonly object _logLock = new();
    private readonly Queue<HardwareLogEntry> _logs = new(LogCapacity);

    private volatile HardwareConnectionState _state = HardwareConnectionState.Disconnected;
    private DateTimeOffset? _connectedAt;
    private DateTimeOffset? _lastDisconnectedAt;
    private HardwareConfigItem[] _configSnapshot = [];
    private long _lastDataReceivedTicksUtc;
    private int _responseOffline;
    private int _disposed;

    /// <param name="name">实例名（全局唯一）</param>
    /// <param name="typeId">插件类型标识（与配置项 TypeId 匹配）</param>
    /// <param name="displayTypeKey">类型显示名本地化资源键</param>
    /// <param name="category">硬件类别</param>
    protected HardwareDeviceBase(string name, string typeId, string displayTypeKey, HardwareCategory category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayTypeKey);

        Name = name;
        TypeId = typeId;
        DisplayTypeKey = displayTypeKey;
        Category = category;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public string TypeId { get; }

    /// <inheritdoc />
    public string DisplayTypeKey { get; }

    /// <inheritdoc />
    public HardwareCategory Category { get; }

    /// <inheritdoc />
    public bool AutoStart { get; set; } = true;

    /// <inheritdoc />
    public bool AutoReconnect { get; set; } = false;

    /// <inheritdoc />
    public int ReconnectIntervalSeconds { get; set; } = 0;

    /// <inheritdoc />
    public virtual HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.ActiveProbe;

    /// <inheritdoc />
    public virtual IHardwareAddressProvider? CommAddresses => null;

    /// <inheritdoc />
    public DateTimeOffset? LastHeartbeatOkAt { get; private set; }

    /// <inheritdoc />
    public HardwareConnectionState State => _state;

    protected virtual bool PreserveErrorStateOnDisconnect => false;

    /// <inheritdoc />
    public DateTimeOffset? ConnectedAt
    {
        get
        {
            lock (_stateLock)
            {
                return _connectedAt;
            }
        }
    }

    /// <inheritdoc />
    public DateTimeOffset? LastDisconnectedAt
    {
        get
        {
            lock (_stateLock)
            {
                return _lastDisconnectedAt;
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler<HardwareStateChangedEventArgs>? StateChanged;

    /// <inheritdoc />
    public event EventHandler<HardwareLogEntry>? LogAppended;

    /// <inheritdoc />
    public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => _configSnapshot;

    /// <inheritdoc />
    public IReadOnlyList<HardwareLogEntry> LogEntries
    {
        get
        {
            lock (_logLock)
            {
                return [.. _logs];
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        // 原子迁移到 Connecting（已连接幂等成功；连接中不重复发起）
        HardwareConnectionState previous;
        lock (_stateLock)
        {
            if (_state == HardwareConnectionState.Connected)
            {
                return true;
            }
            if (_state == HardwareConnectionState.Connecting)
            {
                return false;
            }

            previous = _state;
            _state = HardwareConnectionState.Connecting;
        }
        RaiseStateChanged(previous, HardwareConnectionState.Connecting);

        bool success = false;
        string? errorMessage = null;
        try
        {
            success = await OnConnectCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消不视为错误：回到未连接状态
            lock (_stateLock)
            {
                previous = _state;
                _state = HardwareConnectionState.Disconnected;
                _connectedAt = null;
                _lastDisconnectedAt = DateTimeOffset.Now;
            }
            RaiseStateChanged(previous, HardwareConnectionState.Disconnected);
            AppendLog(HardwareLogLevel.Warn, "连接已取消");
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            success = false;
        }

        lock (_stateLock)
        {
            previous = _state;
            _state = success ? HardwareConnectionState.Connected : HardwareConnectionState.Error;
            if (success)
            {
                _connectedAt = DateTimeOffset.Now;
            }
            else
            {
                // 契约：未连接时 ConnectedAt 为 null，重连失败不得残留旧会话时间
                _connectedAt = null;
                _lastDisconnectedAt = DateTimeOffset.Now;
            }
        }
        if (success)
        {
            Interlocked.Exchange(ref _responseOffline, 0);
        }
        RaiseStateChanged(previous, _state);

        AppendLog(
            success ? HardwareLogLevel.Info : HardwareLogLevel.Error,
            success
                ? "连接成功"
                : errorMessage is null ? "连接失败" : $"连接失败：{errorMessage}");
        return success;
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        lock (_stateLock)
        {
            if (_state == HardwareConnectionState.Disconnected)
            {
                return;
            }
        }

        try
        {
            await OnDisconnectCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 断开异常不中断资源清理；最终状态由 PreserveErrorStateOnDisconnect 策略决定
            AppendLog(HardwareLogLevel.Warn, $"断开异常：{ex.Message}");
        }

        HardwareConnectionState previous;
        HardwareConnectionState nextState;
        lock (_stateLock)
        {
            previous = _state;
            nextState = PreserveErrorStateOnDisconnect && previous == HardwareConnectionState.Error
                ? HardwareConnectionState.Error
                : HardwareConnectionState.Disconnected;
            _state = nextState;
            _connectedAt = null;
            _lastDisconnectedAt = DateTimeOffset.Now;
        }
        RaiseStateChanged(previous, nextState);
        AppendLog(nextState == HardwareConnectionState.Error ? HardwareLogLevel.Error : HardwareLogLevel.Info,
            nextState == HardwareConnectionState.Error ? "断开后仍有安全或通信故障，保持错误状态" : "已断开连接");
    }

    /// <summary>
    /// 连接核心逻辑（子类实现 IO 启动，不做状态管理，状态由基类模板维护）。
    /// 返回 false 表示连接失败；抛出的异常由基类捕获并转为 Error 状态。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>连接是否成功</returns>
    protected abstract Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 心跳探测模板（供统一心跳服务调用）：成功时更新 <see cref="LastHeartbeatOkAt"/>。
    /// None 模式直接视为存活，不进入子类探测。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>设备是否存活</returns>
    public async Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default)
    {
        if (ProbeMode == HeartbeatProbeMode.None)
        {
            return true;
        }

        bool alive = await OnProbeAliveAsync(cancellationToken).ConfigureAwait(false);
        if (alive)
        {
            LastHeartbeatOkAt = DateTimeOffset.Now;
        }
        return alive;
    }

    /// <summary>
    /// 子类心跳探测核心（默认：ActiveProbe 视为存活、DataFreshness 按最近收帧时间判新鲜度）。
    /// 抛出的异常由心跳服务捕获并计为一次探测失败。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>设备是否存活</returns>
    protected virtual Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
    {
        if (ProbeMode != HeartbeatProbeMode.DataFreshness)
        {
            return Task.FromResult(true);
        }

        long ticks = Interlocked.Read(ref _lastDataReceivedTicksUtc);
        if (ticks == 0)
        {
            // 从未收帧（未开始采集/刚连接）视为存活，避免停机误判
            return Task.FromResult(true);
        }

        double ageSeconds = (UtcNowTicks() - ticks) / (double)TimeSpan.TicksPerSecond;
        return Task.FromResult(ageSeconds <= DataFreshnessWindowSeconds);
    }

    /// <summary>记录一次数据接收时刻（采集类设备在收帧/轮询回调处调用，供 DataFreshness 判定）</summary>
    protected void TouchDataReceived()
    {
        Interlocked.Exchange(ref _lastDataReceivedTicksUtc, UtcNowTicks());
    }

    /// <summary>指令收发通道是否因未收到返回内容而被标记为离线。</summary>
    protected bool IsResponseOffline => Volatile.Read(ref _responseOffline) != 0;

    /// <summary>发送指令未收到任何返回内容（超时或连接中断）时标记设备离线。</summary>
    protected void MarkNoResponseOffline(string reason)
    {
        if (Interlocked.Exchange(ref _responseOffline, 1) == 0)
        {
            if (State == HardwareConnectionState.Connected)
            {
                SetState(HardwareConnectionState.Error);
            }
            AppendLog(HardwareLogLevel.Warn, $"指令未收到返回内容，设备标记为离线：{reason}");
        }
    }

    /// <summary>收到仪表任意返回内容（即使无法解析）时清除离线标记并恢复已连接状态。</summary>
    protected void MarkResponseReceivedOnline()
    {
        if (Interlocked.Exchange(ref _responseOffline, 0) == 0)
        {
            return;
        }
        if (State == HardwareConnectionState.Error)
        {
            SetState(HardwareConnectionState.Connected);
        }
        AppendLog(HardwareLogLevel.Info, "收到仪表返回内容，通信状态恢复为已连接");
    }

    /// <summary>
    /// 共享心跳探活助手（双向）：供各硬件 <see cref="OnProbeAliveAsync"/> 内部调用，
    /// 落实「心跳由各硬件自行读取/写入固定心跳地址」。
    /// 地址来源优先 <see cref="CommAddresses"/> 声明的固定心跳读/写槽，未声明时回退设备内置默认地址：
    /// <list type="bullet">
    /// <item>两向皆无地址 → 视为存活（无从探活，不判失败）；</item>
    /// <item>写向有地址且传入写委托 → 先下发心跳/喂狗（写值语义由设备委托自行封装，
    /// 如本地计数递增/置位），写异常由心跳服务计为一次探测失败；</item>
    /// <item>读向有地址且传入读委托 → 返回读结果；仅写无读的设备写成功即存活。</item>
    /// </list>
    /// 支持仅读/仅写/双向三种组合，异常/超时由统一心跳服务 ProbeWithTimeoutAsync 计失败。
    /// </summary>
    /// <param name="readAddressOnce">「读一次指定地址判成功」委托（无读向可传 null）</param>
    /// <param name="writeAddressOnce">「向指定地址下发一次心跳」委托（无写向可传 null）</param>
    /// <param name="fallbackReadAddress">心跳读槽未声明时的设备内置回退地址（可空）</param>
    /// <param name="fallbackWriteAddress">心跳写槽未声明时的设备内置回退地址（可空）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>设备是否存活</returns>
    protected async Task<bool> ProbeHeartbeatAsync(
        Func<string, CancellationToken, Task<bool>>? readAddressOnce,
        Func<string, CancellationToken, Task>? writeAddressOnce,
        string? fallbackReadAddress,
        string? fallbackWriteAddress,
        CancellationToken cancellationToken)
    {
        string? readAddress = null;
        string? writeAddress = null;
        if (CommAddresses is { } addresses)
        {
            if (addresses.TryGetHeartbeatRead(out HardwareAddress hbRead))
            {
                readAddress = hbRead.PhysicalAddress;
            }
            if (addresses.TryGetHeartbeatWrite(out HardwareAddress hbWrite))
            {
                writeAddress = hbWrite.PhysicalAddress;
            }
        }
        readAddress ??= fallbackReadAddress;
        writeAddress ??= fallbackWriteAddress;

        if (string.IsNullOrEmpty(readAddress) && string.IsNullOrEmpty(writeAddress))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(writeAddress) && writeAddressOnce is not null)
        {
            await writeAddressOnce(writeAddress, cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrEmpty(readAddress) && readAddressOnce is not null)
        {
            return await readAddressOnce(readAddress, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    private static long UtcNowTicks() => DateTime.UtcNow.Ticks;

    /// <summary>
    /// 断开核心逻辑（子类实现 IO 停止，须幂等）。
    /// 抛出的异常由基类捕获并记录；默认置为 Disconnected，安全敏感设备可保留 Error。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    protected abstract Task OnDisconnectCoreAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 更新连接状态（供子类在运行期检测到错误时调用，如接收循环异常；
    /// 也包括读写路径探活/直通成功后直接置 Connected 的自愈恢复场景）。
    /// 跨态迁移同步收敛会话记账：进入 Connected 记 <see cref="ConnectedAt"/>
    /// （新会话起点），离开 Connected 时将其归 null 并记 <see cref="LastDisconnectedAt"/>；
    /// 同态调用幂等返回，不重开会话时钟。
    /// </summary>
    /// <param name="state">新状态</param>
    protected void SetState(HardwareConnectionState state)
    {
        HardwareConnectionState previous;
        lock (_stateLock)
        {
            if (_state == state)
            {
                return;
            }
            previous = _state;
            _state = state;
            // 自愈恢复不走 ConnectAsync 模板，若不在此记账，PLC 重连成功后
            // 底部连接灯卡片与设备主页卡片将无“连接时间/运行时间”
            if (state == HardwareConnectionState.Connected)
            {
                _connectedAt = DateTimeOffset.Now;
            }
            else if (previous == HardwareConnectionState.Connected)
            {
                _connectedAt = null;
                _lastDisconnectedAt = DateTimeOffset.Now;
            }
        }
        RaiseStateChanged(previous, state);
    }

    /// <summary>
    /// 追加一条内存日志（同时触发 <see cref="LogAppended"/>）。
    /// 超出缓冲容量时覆盖最旧条目。
    /// </summary>
    /// <param name="level">日志级别</param>
    /// <param name="message">日志消息</param>
    protected void AppendLog(HardwareLogLevel level, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var entry = new HardwareLogEntry
        {
            Timestamp = DateTimeOffset.Now,
            Level = level,
            Message = message
        };
        lock (_logLock)
        {
            if (_logs.Count >= LogCapacity)
            {
                _logs.Dequeue();
            }
            _logs.Enqueue(entry);
        }
        LogAppended?.Invoke(this, entry);
    }

    /// <summary>
    /// 设置只读配置快照（设备主页配置参数区展示用，标签须已本地化）。
    /// 可由实现类在构造时设置，或由插件工厂创建后统一调用。
    /// </summary>
    /// <param name="items">配置项集合（空集合表示无配置项）</param>
    public void SetConfigurationSnapshot(IEnumerable<HardwareConfigItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _configSnapshot = [.. items];
    }

    /// <summary>
    /// 对象已释放时抛出 <see cref="ObjectDisposedException"/>（供子类保护公开方法）。
    /// </summary>
    protected void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 释放硬件资源（子类重写，须幂等）。
    /// </summary>
    /// <param name="disposing">true = 显式调用 Dispose</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    private void RaiseStateChanged(HardwareConnectionState oldState, HardwareConnectionState newState)
    {
        if (oldState == newState)
        {
            return;
        }
        StateChanged?.Invoke(this, new HardwareStateChangedEventArgs(oldState, newState));
    }
}
