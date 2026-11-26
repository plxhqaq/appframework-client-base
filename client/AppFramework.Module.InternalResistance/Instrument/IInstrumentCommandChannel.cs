namespace AppFramework.Module.InternalResistance.Instrument;

/// <summary>仪器命令最小面（便于用假实现测执行器）。</summary>
public interface IInstrumentCommandChannel
{
    Task<string> QueryAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default);
    Task SendAsync(string command, CancellationToken cancellationToken = default);
}
