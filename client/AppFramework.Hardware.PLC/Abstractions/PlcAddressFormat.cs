using System.Globalization;
using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Hardware.PLC.Abstractions;

/// <summary>
/// 按 PLC 类型生成整字地址串。
/// <para>
/// 模块侧的握手偏移（+1 请求字 / +10 应答字 / +13 结果字 / +20 条码区）是协议语义，与品牌无关；
/// 但地址串的写法随品牌不同：基恩士 MC 用 <c>DM{地址}</c>，Modbus（TCP/RTU）用纯数字字符串。
/// 模块不得再自行拼地址串，统一经本方法或 <c>IPlcWordAccess.Word</c> 生成。
/// </para>
/// </summary>
public static class PlcAddressFormat
{
    /// <summary>按 PLC 类型生成地址串（未知类型按 Modbus 数字地址处理）。</summary>
    public static string Word(string? plcTypeId, int addressStart, int offset)
        => IsKeyence(plcTypeId)
            ? $"DM{addressStart + offset}"
            : (addressStart + offset).ToString(CultureInfo.InvariantCulture);

    /// <summary>该类型是否使用基恩士 DM 风格地址。</summary>
    public static bool IsKeyence(string? plcTypeId)
        => string.Equals(plcTypeId, HardwareDeviceTypes.KeyenceMc, StringComparison.OrdinalIgnoreCase);

    /// <summary>按 PLC 类型生成独立位地址串（基恩士 MR{n}，Modbus 线圈数字地址）。</summary>
    public static string Bit(string? plcTypeId, int addressStart, int offset)
        => IsKeyence(plcTypeId)
            ? $"MR{addressStart + offset}"
            : (addressStart + offset).ToString(CultureInfo.InvariantCulture);

    /// <summary>按模式/地址起始/偏移/位号生成信号描述（字内位统一以整字地址 + 位号表示，读改写兼容所有品牌）。</summary>
    public static PlcSignalAddress Signal(string? plcTypeId, PlcSignalMode mode, int addressStart, int offset, int bitIndex = 0)
    {
        if (bitIndex is < 0 or > 15) throw new ArgumentOutOfRangeException(nameof(bitIndex));
        return mode switch
        {
            PlcSignalMode.Word => new(mode, Word(plcTypeId, addressStart, offset)),
            PlcSignalMode.StandaloneBit => new(mode, Bit(plcTypeId, addressStart, offset)),
            PlcSignalMode.WordBit => new(mode, Word(plcTypeId, addressStart, offset), bitIndex),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }
}
