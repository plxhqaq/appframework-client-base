using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.ResistanceTest.Protocol;

/// <summary>PLC 协议最小整字面，现场握手套接只依赖此接口。</summary>
public interface IPlcWordAccess
{
    Task<ushort> ReadWordAsync(string address, CancellationToken cancellationToken = default);
    Task WriteWordAsync(string address, ushort value, CancellationToken cancellationToken = default);
    Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default);
}

public sealed class PlcClientWordAccess(IPlcClient plc) : IPlcWordAccess
{
    private readonly IPlcClient _plc = plc ?? throw new ArgumentNullException(nameof(plc));
    public Task<ushort> ReadWordAsync(string address, CancellationToken cancellationToken = default)
        => _plc.ReadAsync<ushort>(address, cancellationToken);
    public Task WriteWordAsync(string address, ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteAsync(address, value, cancellationToken);
    public Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default)
        => _plc is IPlcStringReader reader
            ? reader.ReadStringAsync(address, length, cancellationToken)
            : _plc.ReadAsync<string>(address, cancellationToken);
}
