using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android;

/// <summary>
/// 显式序列号 Android 设备。所有设备命令在同一信号量内串行，并按单调时钟计算
/// 上次实际启动时间；实际最小间隔为统一间隔与 Read/Write/Special 语义间隔的较大值。
/// </summary>
public sealed class AdbAndroidDevice : HardwareDeviceBase, IAndroidBoardDevice
{
    private readonly IAdbCommandTransport _transport;
    private readonly AdbConnectionOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private long _lastCommandStartedTimestamp;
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
            await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            cancellationToken.ThrowIfCancellationRequested();

            TimeSpan minimumInterval = GetMinimumInterval(kind);
            long now = _timeProvider.GetTimestamp();
            long previous = Volatile.Read(ref _lastCommandStartedTimestamp);
            if (previous != 0)
            {
                TimeSpan elapsed = _timeProvider.GetElapsedTime(previous, now);
                TimeSpan remaining = minimumInterval - elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, _timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref _lastCommandStartedTimestamp, _timeProvider.GetTimestamp());

            List<string> processArguments = new(arguments.Count + (serialScoped ? 2 : 0));
            if (serialScoped)
            {
                processArguments.Add("-s");
                processArguments.Add(SerialNumber);
            }
            processArguments.AddRange(arguments);

            return await _transport.ExecuteAsync(
                processArguments,
                _options.CommandTimeout,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (entered) _commandGate.Release();
        }
    }

    private TimeSpan GetMinimumInterval(AndroidCommandKind kind)
    {
        int semanticIntervalMs = kind switch
        {
            AndroidCommandKind.Read => _options.ReadIntervalMs,
            AndroidCommandKind.Write => _options.WriteIntervalMs,
            AndroidCommandKind.Special => _options.SpecialIntervalMs,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return TimeSpan.FromMilliseconds(Math.Max(_options.DefaultIntervalMs, semanticIntervalMs));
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
