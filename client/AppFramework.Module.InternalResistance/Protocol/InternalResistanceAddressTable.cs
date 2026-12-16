using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>PLC 握手地址表（整字协议；位语义经掩码解析）。</summary>
public static class InternalResistanceAddressTable
{
    public const int StartRequestWordOffset = 1;
    public const int AckWordOffset = 10;
    public const int ResultWordOffset = 13;
    public const int ValidationFailWordOffset = 14;
    public const int BarcodeWordOffset = 20;
    public const int BarcodeCharCount = 24;

    public const ushort AckIdle = 0;
    public const ushort AckResultReady = 1;
    public const ushort AckTesting = 2;

    public const ushort ResultOk = 1;
    public const ushort ResultNg = 2;

    /// <summary>按 PLC 类型生成地址串（基恩士 DM / Modbus 纯数字）。</summary>
    public static string Word(string? plcTypeId, int addressStart, int offset)
        => PlcAddressFormat.Word(plcTypeId, addressStart, offset);

    public static IReadOnlyList<InternalResistanceAddressEntry> ForSubStation(
        InternalResistanceSubStation sub, string? plcTypeId = null) =>
    [
        new("StartRequest", "IR_Addr_StartRequest", Word(plcTypeId, sub.AddressStart, StartRequestWordOffset), "bit0"),
        new("ResetRequest", "IR_Addr_ResetRequest", Word(plcTypeId, sub.AddressStart, StartRequestWordOffset), "bit1"),
        new("AckWord", "IR_Addr_AckWord", Word(plcTypeId, sub.AddressStart, AckWordOffset), "ushort"),
        new("ResultWord", "IR_Addr_ResultWord", Word(plcTypeId, sub.AddressStart, ResultWordOffset), "ushort"),
        new("ValidationFail", "IR_Addr_ValidationFail", Word(plcTypeId, sub.AddressStart, ValidationFailWordOffset), "bit0"),
        new("Barcode", "IR_Addr_Barcode", Word(plcTypeId, sub.AddressStart, BarcodeWordOffset), "string24")
    ];
}

public sealed record InternalResistanceAddressEntry(
    string Key,
    string DescriptionKey,
    string Address,
    string DataType);
