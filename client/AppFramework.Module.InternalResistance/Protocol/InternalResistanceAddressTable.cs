using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>
/// 电子测试点位表地址表：按 PLC 工位号取显式字地址，字内位号对应点位表的 .0/.1；
/// 地址串按 PLC 类型生成（基恩士 <c>DM{字}</c>，Modbus 纯数字）。
/// </summary>
public static class InternalResistanceAddressTable
{
    public const int BarcodeCharCount = 24;

    public const ushort AckIdle = 0;
    public const ushort AckResultReady = 1;
    public const ushort AckTesting = 2;

    public const ushort ResultOk = 1;
    public const ushort ResultNg = 2;

    /// <summary>按 PLC 类型生成地址串（基恩士 DM / Modbus 纯数字）。</summary>
    public static string Word(string? plcTypeId, int word) => PlcAddressFormat.Word(plcTypeId, word, 0);

    public static IReadOnlyList<InternalResistanceAddressEntry> ForStation(
        int plcStationNumber, string? plcTypeId = null) =>
        ForConfig(InternalResistancePlcStationMap.Resolve(plcStationNumber), plcTypeId);

    public static IReadOnlyList<InternalResistanceAddressEntry> ForConfig(
        InternalResistancePlcStationConfig config, string? plcTypeId = null) =>
    [
        Bit("Trigger", "IR_Addr_Trigger", config.Trigger, plcTypeId),
        Bit("ResultReceived", "IR_Addr_ResultReceived", config.ResultReceived, plcTypeId),
        new("Barcode", "IR_Addr_Barcode", Word(plcTypeId, config.BarcodeWord), "string24"),
        Bit("TestComplete", "IR_Addr_TestComplete", config.TestComplete, plcTypeId),
        Bit("TriggerReply", "IR_Addr_TriggerReply", config.TriggerReply, plcTypeId),
        Bit("ResultOk", "IR_Addr_ResultOk", config.ResultOk, plcTypeId),
        Bit("ResultNg", "IR_Addr_ResultNg", config.ResultNg, plcTypeId),
        new("HeartbeatRead", "IR_Addr_HeartbeatRead", Word(plcTypeId, config.HeartbeatReadWord), "ushort"),
        new("HeartbeatWrite", "IR_Addr_HeartbeatWrite", Word(plcTypeId, config.HeartbeatWriteWord), "ushort"),
        new("HeartbeatFlow", "IR_Addr_HeartbeatFlow", Word(plcTypeId, config.HeartbeatFlowWord), "ushort")
    ];

    private static InternalResistanceAddressEntry Bit(
        string key, string descriptionKey, InternalResistancePlcSignalAddress signal, string? plcTypeId) =>
        new(key, descriptionKey, Word(plcTypeId, signal.Word), "bit", signal.Bit);
}

public sealed record InternalResistanceAddressEntry(
    string Key,
    string DescriptionKey,
    string Address,
    string DataType,
    int? BitIndex = null);
