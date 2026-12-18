using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.Capacitance.Protocol;

/// <summary>字内位信号占位：Word 为字地址，Bit 为字内位号（0–15，对应点位表 DMxxxx.0/.1）。</summary>
public sealed record CapacitancePlcSignalAddress(int Word, int Bit)
{
    public ushort Mask => PlcBitOperations.BitMask(Bit);
}

/// <summary>电容模块按 PLC 工位号写死的通讯映射（与 PLC 现场确认后直接维护代码，不开放设置）。</summary>
public sealed record CapacitancePlcStationConfig(
    int PlcStationNumber,
    CapacitancePlcSignalAddress Trigger,
    CapacitancePlcSignalAddress ResultReceived,
    int BarcodeWord,
    CapacitancePlcSignalAddress TestComplete,
    CapacitancePlcSignalAddress TriggerReply,
    CapacitancePlcSignalAddress ResultOk,
    CapacitancePlcSignalAddress ResultNg)
{
    public int RequestWord => Trigger.Word;
    public int AckWord => TestComplete.Word;
    public int ResultWord => ResultOk.Word;
}

public static class CapacitancePlcStationMap
{
    /// <summary>
    /// 按电子测试 PLC 点位表确认的电容 DM9 组地址：
    /// 1# 触发 DM901.0 / 收结果完成 DM901.1 / 测试完成 DM910.0 / 触发回复 DM910.1 / OK DM913.0 / NG DM913.1；
    /// 2# 触发 DM902.0 / 收结果完成 DM902.1 / 测试完成 DM911.0 / 触发回复 DM911.1 / OK DM914.0 / NG DM914.1。
    /// 点位表未单独列出电容条码区，沿用整线电子测试产品 SN 区 DM320/DM340（与内阻共用）；
    /// 心跳由基恩士 PLC 硬件层统一维护（DM3000/DM3002），本模块不维护工站内部心跳；
    /// 通用总结果 DM315.0/.1 与 MR10502/MR10512 由 PLC 侧汇总使用。
    /// </summary>
    public static IReadOnlyList<CapacitancePlcStationConfig> Stations { get; } =
    [
        new(
            PlcStationNumber: 1,
            Trigger: new(901, 0),
            ResultReceived: new(901, 1),
            BarcodeWord: 320,
            TestComplete: new(910, 0),
            TriggerReply: new(910, 1),
            ResultOk: new(913, 0),
            ResultNg: new(913, 1)),
        new(
            PlcStationNumber: 2,
            Trigger: new(902, 0),
            ResultReceived: new(902, 1),
            BarcodeWord: 340,
            TestComplete: new(911, 0),
            TriggerReply: new(911, 1),
            ResultOk: new(914, 0),
            ResultNg: new(914, 1))
    ];

    /// <summary>按 PLC 工位号取映射；0 或超出映射范围时回退到第一个有效映射（工位 1）。</summary>
    public static CapacitancePlcStationConfig Resolve(int plcStationNumber) =>
        Stations.FirstOrDefault(s => s.PlcStationNumber == plcStationNumber) ?? Stations[0];
}
