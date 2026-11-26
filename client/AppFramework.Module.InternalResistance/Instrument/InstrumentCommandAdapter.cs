using AppFramework.Hardware.Instrument;

namespace AppFramework.Module.InternalResistance.Instrument;

/// <summary>IInstrumentDevice → 命令接口；把档案触发超时传递到设备传输层。</summary>
public sealed class InstrumentCommandAdapter(IInstrumentDevice device) : IInstrumentCommandChannel
{
    private readonly IInstrumentDevice _device = device ?? throw new ArgumentNullException(nameof(device));

    public async Task<string> QueryAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            // 直接等待设备任务，确保取消已到达传输层且其 finally 清理完成后才释放共享命令闸。
            return await _device.QueryAsync(command, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"仪器查询在 {timeout.TotalMilliseconds:0}ms 内未完成");
        }
    }

    public Task SendAsync(string command, CancellationToken cancellationToken = default)
        => _device.SendAsync(command, cancellationToken);
}
