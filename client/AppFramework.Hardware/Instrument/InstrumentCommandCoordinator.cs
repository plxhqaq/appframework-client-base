namespace AppFramework.Hardware.Instrument;

/// <summary>
/// 进程级仪器逻辑命令协调器。配置、触发和读取必须作为一次逻辑操作整体持闸，
/// 并在整个操作（含设备取消清理）期间挂起心跳，避免调试命令或探测占用同一传输层。
/// </summary>
public sealed class InstrumentCommandCoordinator
{
    /// <summary>未使用依赖注入的设备窗口与模块共用的进程实例。</summary>
    public static InstrumentCommandCoordinator Shared { get; } = new();

    private readonly SemaphoreSlim _gate = new(1, 1);

    public InstrumentCommandCoordinator()
    {
    }

    /// <summary>兼容已有调用方持有的命令闸；新代码应共享同一个协调器实例。</summary>
    public InstrumentCommandCoordinator(SemaphoreSlim gate)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    }

    public Task ExecuteAsync(
        IInstrumentDevice? instrument,
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default,
        TimeSpan? gateWaitTimeout = null)
        => ExecuteAsync(instrument, async token =>
        {
            await operation(token).ConfigureAwait(false);
            return true;
        }, cancellationToken, gateWaitTimeout);

    public async Task<T> ExecuteAsync<T>(
        IInstrumentDevice? instrument,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default,
        TimeSpan? gateWaitTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (gateWaitTimeout is { } waitTimeout)
        {
            bool acquired = await _gate.WaitAsync(waitTimeout, cancellationToken).ConfigureAwait(false);
            if (!acquired)
            {
                throw new TimeoutException($"等待共享仪器命令闸超时（{waitTimeout.TotalSeconds:0}s）");
            }
        }
        else
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        IDisposable? heartbeatLease = null;
        try
        {
            heartbeatLease = (instrument as IInstrumentHeartbeatControl)?.SuppressHeartbeat();
            return await operation(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                heartbeatLease?.Dispose();
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
