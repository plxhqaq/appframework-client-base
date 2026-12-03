using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android;

/// <summary>
/// 显式序列号 Android 设备。所有设备命令在同一信号量内串行，并按单调时钟计算
/// 上一条命令收到反馈后的间隔；实际最小间隔为统一间隔、当前 Read/Write/Special 语义间隔
/// 与上一条命令语义间隔三者的最大值，避免主板高频指令保护。
/// </summary>
public sealed class AdbAndroidDevice : HardwareDeviceBase, IAndroidBoardDevice
{
    // 等闸上限 = 上一条命令的反馈超时 + 安全余量。上一条命令最坏占用为“超时 + 有界进程清理”，
    // 余量保证正常排队的命令不会被误判超时；超出才按上一条命令异常滞留处理。
    private static readonly TimeSpan GateWaitAllowance = TimeSpan.FromSeconds(10);

    private readonly IAdbCommandTransport _transport;
    private readonly AdbConnectionOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private long _lastCommandCompletedTimestamp;
    private int _lastCommandIntervalMs;
    private int _disposed;

    /// <summary>创建使用真实 ADB 进程传输的设备。</summary>
    /// <param name="name">硬件实例名。</param>
    /// <param name="options">连接参数。</param>
    public AdbAndroidDevice(string name, AdbConnectionOptions options)
        : this(name, options, CreateTransport(options), TimeProvider.System)
    {
    }

    private static ProcessAdbCommandTransport CreateTransport(AdbConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new ProcessAdbCommandTransport(options.AdbPath);
    }

    internal AdbAndroidDevice(
        string name,
        AdbConnectionOptions options,
        IAdbCommandTransport transport,
        TimeProvider? timeProvider = null)
        : base(name, HardwareDeviceTypes.AdbAndroid, "HSW_PluginAdbAndroid", HardwareCategory.AndroidDevice)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _timeProvider = timeProvider ?? TimeProvider.System;
        SerialNumber = _options.SerialNumber.Trim();
    }

    /// <inheritdoc />
    public string SerialNumber { get; }

    /// <inheritdoc />
    public Task<string> ExecuteAdbAsync(
        IReadOnlyList<string> arguments,
        AndroidCommandKind kind,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDeviceDisposed();
        ValidateCommand(arguments, kind);
        if (State != HardwareConnectionState.Connected)
        {
            throw new InvalidOperationException("Android 设备尚未连接。");
        }

        return ExecuteAdbCoreAsync(arguments, kind, cancellationToken);
    }

    private async Task<string> ExecuteAdbCoreAsync(
        IReadOnlyList<string> arguments,
        AndroidCommandKind kind,
        CancellationToken cancellationToken)
    {
        try
        {
            AdbCommandResult result = await RunCommandAsync(
                arguments,
                kind,
                serialScoped: true,
                cancellationToken).ConfigureAwait(false);
            EnsureSuccessful(result);
            return result.StandardOutput;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AppendLog(HardwareLogLevel.Warn, "ADB 命令已由调用方取消");
            throw;
        }
        catch (TimeoutException ex)
        {
            // 反馈超时不判为通信故障：主板偶尔不回包时由上层按“已收到反馈”继续流程，
            // 若在这里置 Error，后续每条指令都会因“未连接”直接失败，测试只能中止。
            AppendLog(HardwareLogLevel.Warn, $"ADB 命令等待反馈超时：{ex.Message}");
            throw;
        }
        catch (AdbCommandException ex) when (ex.IsTransientConnectionFailure)
        {
            // 设备瞬时掉线（开机瞬间 USB 重枚举）：置为断开而不是通信故障，
            // 让上层可立即重连重发，避免“刚连上下一刻又不存在”把整轮测试判失败。
            if (Volatile.Read(ref _disposed) == 0)
            {
                SetState(HardwareConnectionState.Disconnected);
            }
            AppendLog(HardwareLogLevel.Warn, $"ADB 设备瞬时掉线：{ex.Message}");
            throw;
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0 && State != HardwareConnectionState.Disconnected)
            {
                SetState(HardwareConnectionState.Error);
            }
            AppendLog(HardwareLogLevel.Error, $"ADB 命令执行失败：{ex.Message}");
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        if (State != HardwareConnectionState.Connected) return false;
        return await ProbeAliveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        AdbCommandResult result = await RunCommandAsync(
            ["devices", "-l"],
            AndroidCommandKind.Read,
            serialScoped: false,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccessful(result);

        if (!AdbDeviceListing.ContainsOnlineDevice(result.StandardOutput, SerialNumber))
        {
            throw new InvalidOperationException($"ADB 列表中不存在处于 device 状态的显式设备 {SerialNumber}。");
        }

        AppendLog(HardwareLogLevel.Info, $"ADB 设备连接成功：{SerialNumber}");
        return true;
    }

    /// <inheritdoc />
    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        // 每条 ADB 命令使用独立进程，没有需要关闭的持久 socket 或进程。
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override async Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
    {
        ThrowIfDeviceDisposed();
        if (State != HardwareConnectionState.Connected) return false;

        // 命令闸被占用说明有指令正在正常收发；心跳探测若此时去排队，
        // 会被探测超时误判为掉线并触发断连（测试中途整轮失败）。有在途命令时直接视为在线。
        if (_commandGate.CurrentCount == 0)
        {
            return true;
        }

        try
        {
            AdbCommandResult result = await RunCommandAsync(
                ["devices", "-l"],
                AndroidCommandKind.Read,
                serialScoped: false,
                cancellationToken).ConfigureAwait(false);
            EnsureSuccessful(result);
            return AdbDeviceListing.ContainsOnlineDevice(result.StandardOutput, SerialNumber);
        }
        catch (OperationCanceledException)
        {
            AppendLog(HardwareLogLevel.Warn, "ADB 心跳探测取消或超时");
            return false;
        }
        catch (Exception ex)
        {
            AppendLog(HardwareLogLevel.Warn, $"ADB 心跳探测失败：{ex.Message}");
            return false;
        }
    }

    private async Task<AdbCommandResult> RunCommandAsync(
        IReadOnlyList<string> arguments,
        AndroidCommandKind kind,
        bool serialScoped,
        CancellationToken cancellationToken)
    {
        ThrowIfDeviceDisposed();
        bool entered = false;
        try
        {
            await AcquireCommandGateAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            cancellationToken.ThrowIfCancellationRequested();

            // 间隔从上一条指令收到反馈（进程返回）开始算，保证主板在两条指令之间有足够空闲，
            // 否则高频指令会触发主板保护。切换指令语义时取前后两条的较大间隔。
            int intervalMs = GetMinimumIntervalMs(kind);
            long completed = Volatile.Read(ref _lastCommandCompletedTimestamp);
            if (completed != 0)
            {
                TimeSpan required = TimeSpan.FromMilliseconds(
                    Math.Max(intervalMs, Volatile.Read(ref _lastCommandIntervalMs)));
                TimeSpan elapsed = _timeProvider.GetElapsedTime(completed, _timeProvider.GetTimestamp());
                TimeSpan remaining = required - elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, _timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            List<string> processArguments = new(arguments.Count + (serialScoped ? 2 : 0));
            if (serialScoped)
            {
                processArguments.Add("-s");
                processArguments.Add(SerialNumber);
            }
            processArguments.AddRange(arguments);

            try
            {
                return await _transport.ExecuteAsync(
                    processArguments,
                    _options.CommandTimeout,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // 失败/超时/取消同样视为本条指令已结束，下一轮仍按间隔起算。
                Volatile.Write(ref _lastCommandIntervalMs, intervalMs);
                Volatile.Write(ref _lastCommandCompletedTimestamp, _timeProvider.GetTimestamp());
            }
        }
        finally
        {
            if (entered) _commandGate.Release();
        }
    }

    /// <summary>
    /// 等待命令闸也必须有界：若上一条命令的底层进程/管道异常残留未释放闸，
    /// 无界等待会让本条及整轮测试永远挂住（现场表现为停在某条指令、急停也无法复位）。
    /// 超时按反馈超时处理（抛 <see cref="TimeoutException"/>），上层已有“按已收到反馈继续”的兜底。
    /// </summary>
    private async Task AcquireCommandGateAsync(CancellationToken cancellationToken)
    {
        Task waitTask = _commandGate.WaitAsync(cancellationToken);
        if (waitTask.IsCompletedSuccessfully)
        {
            return;
        }

        TimeSpan gateTimeout = _options.CommandTimeout + GateWaitAllowance;
        Task timeoutTask = Task.Delay(gateTimeout, _timeProvider, cancellationToken);
        Task first = await Task.WhenAny(waitTask, timeoutTask).ConfigureAwait(false);
        if (first == waitTask)
        {
            // 传播等待期间的取消异常。
            await waitTask.ConfigureAwait(false);
            return;
        }

        // 超时放弃等待后，闸可能在稍后释放：立即归还，避免信号量被永久占用。
        _ = waitTask.ContinueWith(
            static (task, state) =>
            {
                if (task.Status == TaskStatus.RanToCompletion)
                {
                    ((SemaphoreSlim)state!).Release();
                }
            },
            _commandGate,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        cancellationToken.ThrowIfCancellationRequested();
        throw new TimeoutException($"等待上一条 ADB 指令结束超时（{gateTimeout.TotalMilliseconds:0}ms）。");
    }

    private int GetMinimumIntervalMs(AndroidCommandKind kind)
    {
        int semanticIntervalMs = kind switch
        {
            AndroidCommandKind.Read => _options.ReadIntervalMs,
            AndroidCommandKind.Write => _options.WriteIntervalMs,
            AndroidCommandKind.Special => _options.SpecialIntervalMs,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return Math.Max(_options.DefaultIntervalMs, semanticIntervalMs);
    }

    private static void EnsureSuccessful(AdbCommandResult result)
    {
        if (!result.IsSuccess)
        {
            throw new AdbCommandException(result.ExitCode, result.StandardOutput, result.StandardError);
        }
    }

    private static void ValidateCommand(IReadOnlyList<string> arguments, AndroidCommandKind kind)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count == 0) throw new ArgumentException("ADB 命令参数不能为空。", nameof(arguments));
        foreach (string argument in arguments)
        {
            ArgumentException.ThrowIfNullOrEmpty(argument);
        }
        if (!Enum.IsDefined(typeof(AndroidCommandKind), kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private void ThrowIfDeviceDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (!disposing || Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _transport.Dispose();
        // 不释放 _commandGate： Dispose 与正在执行的命令可能并发，finally 仍需 Release。
    }
}
