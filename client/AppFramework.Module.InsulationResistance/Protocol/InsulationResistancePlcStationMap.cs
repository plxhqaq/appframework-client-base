using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.InsulationResistance.Protocol;

/// <summary>字内位信号占位：Word 为字地址，Bit 为字内位号（0–15，对应点位表 DMxxxx.0/.1）。</summary>
public sealed record InsulationResistancePlcSignalAddress(int Word, int Bit)
{
    public ushort Mask => PlcBitOperations.BitMask(Bit);
}

/// <summary>绝缘电阻模块按 PLC 工位号写死的通讯映射（与 PLC 现场确认后直接维护代码，不开放设置）。</summary>
public sealed record InsulationResistancePlcStationConfig(
    int PlcStationNumber,
    InsulationResistancePlcSignalAddress Trigger,
    InsulationResistancePlcSignalAddress ResultReceived,
    int BarcodeWord,
    InsulationResistancePlcSignalAddress TestComplete,
    InsulationResistancePlcSignalAddress TriggerReply,
    InsulationResistancePlcSignalAddress ResultOk,
    InsulationResistancePlcSignalAddress ResultNg,
    int HeartbeatReadWord,
    int HeartbeatWriteWord,
    int HeartbeatFlowWord,
    int HeartbeatPeriodMs,
    int HeartbeatTimeoutMs)
{
    public int RequestWord => Trigger.Word;
    public int AckWord => TestComplete.Word;
    public int ResultWord => ResultOk.Word;
}

public static class InsulationResistancePlcStationMap
{
    public const int DefaultHeartbeatPeriodMs = 1000;
    public const int DefaultHeartbeatTimeoutMs = 3000;

    /// <summary>
    /// 按电子测试 PLC 点位表占位：
    /// 1# 触发 DM301.0 / 收结果完成 DM301.1 / 条码 DM320 / 测试完成 DM310.0 / 触发回复 DM310.1 / OK DM313.0 / NG DM313.1；
    /// 2# 触发 DM302.0 / 收结果完成 DM302.1 / 条码 DM340 / 测试完成 DM311.0 / 触发回复 DM311.1 / OK DM314.0 / NG DM314.1；
    /// 心跳读 DM3000、心跳写 DM3002、心跳流程 DM3008。三个模块各自独立维护本表。
    /// </summary>
    public static IReadOnlyList<InsulationResistancePlcStationConfig> Stations { get; } =
    [
        new(
            PlcStationNumber: 1,
            Trigger: new(301, 0),
            ResultReceived: new(301, 1),
            BarcodeWord: 320,
            TestComplete: new(310, 0),
            TriggerReply: new(310, 1),
            ResultOk: new(313, 0),
            ResultNg: new(313, 1),
            HeartbeatReadWord: 3000,
            HeartbeatWriteWord: 3002,
            HeartbeatFlowWord: 3008,
            HeartbeatPeriodMs: DefaultHeartbeatPeriodMs,
            HeartbeatTimeoutMs: DefaultHeartbeatTimeoutMs),
        new(
            PlcStationNumber: 2,
            Trigger: new(302, 0),
            ResultReceived: new(302, 1),
            BarcodeWord: 340,
            TestComplete: new(311, 0),
            TriggerReply: new(311, 1),
            ResultOk: new(314, 0),
            ResultNg: new(314, 1),
            HeartbeatReadWord: 3000,
            HeartbeatWriteWord: 3002,
            HeartbeatFlowWord: 3008,
            HeartbeatPeriodMs: DefaultHeartbeatPeriodMs,
            HeartbeatTimeoutMs: DefaultHeartbeatTimeoutMs)
    ];

    /// <summary>按 PLC 工位号取映射；0 或超出映射范围时回退到第一个有效映射（工位 1）。</summary>
    public static InsulationResistancePlcStationConfig Resolve(int plcStationNumber) =>
        Stations.FirstOrDefault(s => s.PlcStationNumber == plcStationNumber) ?? Stations[0];
}
