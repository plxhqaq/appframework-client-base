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
    InsulationResistancePlcSignalAddress ResultNg)
{
    public int RequestWord => Trigger.Word;
    public int AckWord => TestComplete.Word;
    public int ResultWord => ResultOk.Word;
}

public static class InsulationResistancePlcStationMap
{
    /// <summary>
    /// 按电子测试 PLC 点位表确认的绝缘电阻 DM8 组地址：
    /// 1# 触发 DM801.0 / 收结果完成 DM801.1 / 测试完成 DM810.0 / 触发回复 DM810.1 / OK DM813.0 / NG DM813.1；
    /// 2# 触发 DM802.0 / 收结果完成 DM802.1 / 测试完成 DM811.0 / 触发回复 DM811.1 / OK DM814.0 / NG DM814.1。
    /// 点位表未单独列出绝缘电阻条码区，沿用整线电子测试产品 SN 区 DM320/DM340（与内阻共用）；
    /// 心跳由基恩士 PLC 硬件层统一维护（DM3000/DM3002），本模块不维护工站内部心跳；
    /// 通用总结果 DM315.0/.1 与 MR10501/MR10511 由 PLC 侧汇总使用。
    /// </summary>
    public static IReadOnlyList<InsulationResistancePlcStationConfig> Stations { get; } =
    [
        new(
            PlcStationNumber: 1,
            Trigger: new(801, 0),
            ResultReceived: new(801, 1),
            BarcodeWord: 320,
            TestComplete: new(810, 0),
            TriggerReply: new(810, 1),
            ResultOk: new(813, 0),
            ResultNg: new(813, 1)),
        new(
            PlcStationNumber: 2,
            Trigger: new(802, 0),
            ResultReceived: new(802, 1),
            BarcodeWord: 340,
            TestComplete: new(811, 0),
            TriggerReply: new(811, 1),
            ResultOk: new(814, 0),
            ResultNg: new(814, 1))
    ];

    /// <summary>按 PLC 工位号取映射；0 或超出映射范围时回退到第一个有效映射（工位 1）。</summary>
    public static InsulationResistancePlcStationConfig Resolve(int plcStationNumber) =>
        Stations.FirstOrDefault(s => s.PlcStationNumber == plcStationNumber) ?? Stations[0];
}
