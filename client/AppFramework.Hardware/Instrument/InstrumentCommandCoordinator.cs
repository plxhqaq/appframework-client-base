using System.Collections.Concurrent;

namespace AppFramework.Hardware.Instrument;

/// <summary>
/// 按仪器实例隔离的逻辑命令协调器。配置、触发和读取作为一次整体操作持闸，
/// 并在整个操作（含设备取消清理）期间挂起心跳；不同仪器可并行执行。
/// </summary>
public sealed class InstrumentCommandCoordinator
{
    private static readonly object NullInstrumentKey = new();
    private readonly ConcurrentDictionary<object, SemaphoreSlim> _gates = new(ReferenceEqualityComparer.Instance);
    private readonly SemaphoreSlim? _fixedGate;

    /// <summary>未使用依赖注入的设备窗口与模块共用的进程实例。</summary>
    public static InstrumentCommandCoordinator Shared { get; } = new();

    public InstrumentCommandCoordinator()
    {
    }

    /// <summary>兼容已持有单仪器命令闸的调用方。</summary>
    public InstrumentCommandCoordinator(SemaphoreSlim gate)
    {
        _fixedGate = gate ?? throw new ArgumentNullException(nameof(gate));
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
        SemaphoreSlim gate = _fixedGate ?? _gates.GetOrAdd(instrument ?? NullInstrumentKey, static _ => new SemaphoreSlim(1, 1));

        if (gateWaitTimeout is { } waitTimeout)
        {
            bool acquired = await gate.WaitAsync(waitTimeout, cancellationToken).ConfigureAwait(false);
            if (!acquired)
            {
                throw new TimeoutException($"等待仪器 {instrument?.Name ?? "-"} 命令闸超时（{waitTimeout.TotalSeconds:0}s）");
            }
        }
        else
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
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
                gate.Release();
            }
        }
    }
}
