using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.InsulationResistance.Protocol;

/// <summary>PLC 协议最小整字面，现场握手套接只依赖此接口。</summary>
public interface IPlcWordAccess
{
    /// <summary>
    /// 按底层 PLC 类型生成整字地址串（基恩士 <c>DM{地址}</c>、Modbus 纯数字）。
    /// 默认实现按基恩士格式，仅供测试替身使用；生产实现必须按实际绑定类型覆盖。
    /// </summary>
    string Word(int addressStart, int offset) => $"DM{addressStart + offset}";

    Task<ushort> ReadWordAsync(string address, CancellationToken cancellationToken = default);
    Task WriteWordAsync(string address, ushort value, CancellationToken cancellationToken = default);

    /// <summary>
    /// 按位写同一整字内的若干位（读改写保留其余位）。默认实现仅供测试替身使用；
    /// 生产实现覆盖为经 PLC 客户端互斥闸门的同字原子读改写。
    /// </summary>
    async Task WriteBitsAsync(string address, IReadOnlyList<(int BitIndex, bool Value)> bits,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bits);
        if (bits.Count == 0) return;
        ushort word = await ReadWordAsync(address, cancellationToken).ConfigureAwait(false);
        foreach ((int bitIndex, bool value) in bits)
        {
            word = value ? PlcBitOperations.SetBit(word, bitIndex) : PlcBitOperations.ClearBit(word, bitIndex);
        }
        await WriteWordAsync(address, word, cancellationToken).ConfigureAwait(false);
    }

    Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default);
}

public sealed class PlcClientWordAccess(IPlcClient plc) : IPlcWordAccess
{
    private readonly IPlcClient _plc = plc ?? throw new ArgumentNullException(nameof(plc));

    public string Word(int addressStart, int offset) => PlcAddressFormat.Word(_plc.TypeId, addressStart, offset);

    public Task<ushort> ReadWordAsync(string address, CancellationToken cancellationToken = default)
        => _plc.ReadAsync<ushort>(address, cancellationToken);
    public Task WriteWordAsync(string address, ushort value, CancellationToken cancellationToken = default)
        => _plc.WriteAsync(address, value, cancellationToken);
    public Task WriteBitsAsync(string address, IReadOnlyList<(int BitIndex, bool Value)> bits,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bits);
        if (bits.Count == 0) return Task.CompletedTask;
        List<(PlcSignalAddress Signal, bool Value)> writes = new(bits.Count);
        foreach ((int bitIndex, bool value) in bits)
        {
            writes.Add((new PlcSignalAddress(PlcSignalMode.WordBit, address, bitIndex), value));
        }
        return PlcSignalIo.WriteManyAsync(_plc, writes, cancellationToken);
    }
    public Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default)
        => _plc is IPlcStringReader reader
            ? reader.ReadStringAsync(address, length, cancellationToken)
            : _plc.ReadAsync<string>(address, cancellationToken);
}
