namespace AppFramework.Hardware.PLC.Abstractions;

/// <summary>
/// 工站内部 PLC 心跳通道：与硬件层 PLC 连接心跳相互独立，按周期写心跳字并读回显，
/// 超时置超时状态，收到非零回显后自动恢复，不修改 PLC 硬件 watchdog 配置。
/// </summary>
public sealed class PlcInternalHeartbeatChannel
{
    private readonly PlcHeartbeatMonitor _monitor;
    private readonly string _readAddress;
    private readonly string _writeAddress;
    private ushort _sequence;

    public PlcInternalHeartbeatChannel(
        string? readAddress,
        string? writeAddress,
        int periodMs,
        int timeoutMs,
        Func<DateTimeOffset>? clock = null)
    {
        _readAddress = readAddress?.Trim() ?? string.Empty;
        _writeAddress = writeAddress?.Trim() ?? string.Empty;
        int period = Math.Clamp(periodMs, 100, 60000);
        int timeout = Math.Clamp(timeoutMs, period, 120000);
        _monitor = new PlcHeartbeatMonitor(
            TimeSpan.FromMilliseconds(period),
            TimeSpan.FromMilliseconds(timeout),
            (clock ?? (() => DateTimeOffset.UtcNow))());
    }

    public bool IsEnabled => _readAddress.Length > 0 || _writeAddress.Length > 0;

    public bool IsTimedOut => _monitor.IsTimedOut;

    public DateTimeOffset? LastWritten => _monitor.LastWritten;

    public DateTimeOffset? LastAcknowledged => _monitor.LastAcknowledged;

    public async Task PollAsync(
        Func<string, CancellationToken, Task<ushort>> readWord,
        Func<string, ushort, CancellationToken, Task> writeWord,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(readWord);
        ArgumentNullException.ThrowIfNull(writeWord);
        if (!IsEnabled)
        {
            return;
        }

        if (_writeAddress.Length > 0 && _monitor.IsWriteDue(now))
        {
            _sequence = _sequence == ushort.MaxValue ? (ushort)1 : (ushort)(_sequence + 1);
            await writeWord(_writeAddress, _sequence, cancellationToken).ConfigureAwait(false);
            _monitor.MarkWritten(now);
        }

        bool acknowledged;
        if (_readAddress.Length > 0)
        {
            ushort echo = await readWord(_readAddress, cancellationToken).ConfigureAwait(false);
            acknowledged = echo != 0;
        }
        else
        {
            acknowledged = true;
        }

        if (acknowledged)
        {
            _monitor.MarkAcknowledged(now);
        }
        else
        {
            _monitor.EvaluateTimeout(now);
        }
    }
}
