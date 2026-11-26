using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>PLC 握手地址表（整字协议；位语义经掩码解析）。</summary>
public static class InternalResistanceAddressTable
{
    public const int StartRequestWordOffset = 1;
    public const int AckWordOffset = 10;
    public const int ResultWordOffset = 13;
    public const int BarcodeWordOffset = 20;
    public const int BarcodeCharCount = 24;

    public const ushort AckIdle = 0;
    public const ushort AckResultReady = 1;
    public const ushort AckTesting = 2;

    public const ushort ResultOk = 1;
    public const ushort ResultNg = 2;

    public static string Word(int addressStart, int offset) => $"DM{addressStart + offset}";

    public static IReadOnlyList<InternalResistanceAddressEntry> ForSubStation(InternalResistanceSubStation sub) =>
    [
        new("StartRequest", "IR_Addr_StartRequest", Word(sub.AddressStart, StartRequestWordOffset), "bit0"),
        new("ResetRequest", "IR_Addr_ResetRequest", Word(sub.AddressStart, StartRequestWordOffset), "bit1"),
        new("AckWord", "IR_Addr_AckWord", Word(sub.AddressStart, AckWordOffset), "ushort"),
        new("ResultWord", "IR_Addr_ResultWord", Word(sub.AddressStart, ResultWordOffset), "ushort"),
        new("Barcode", "IR_Addr_Barcode", Word(sub.AddressStart, BarcodeWordOffset), "string24")
    ];
}

public sealed record InternalResistanceAddressEntry(
    string Key,
    string DescriptionKey,
    string Address,
    string DataType);
