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
    public Task<string> ReadStringAsync(string address, int length, CancellationToken cancellationToken = default)
        => _plc is IPlcStringReader reader
            ? reader.ReadStringAsync(address, length, cancellationToken)
            : _plc.ReadAsync<string>(address, cancellationToken);
}
