using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>IPlcClient → 整字访问适配器；有 IPlcStringReader 时按定长读。</summary>
public sealed class PlcClientWordAccess(IPlcClient plc) : IPlcWordAccess
{
    private readonly IPlcClient _plc = plc ?? throw new ArgumentNullException(nameof(plc));

    public string Word(int addressStart, int offset) => PlcAddressFormat.Word(_plc.TypeId, addressStart, offset);

    public Task<ushort> ReadWordAsync(string address, CancellationToken cancellationToken = default)
        => _plc.ReadAsync<ushort>(address, cancellationToken);

    public Task WriteWordAsync(string address, ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteAsync(address, value, cancellationToken);

    public Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default)
        => _plc is IPlcStringReader reader
            ? reader.ReadStringAsync(address, length, cancellationToken)
            : _plc.ReadAsync<string>(address, cancellationToken);
}
