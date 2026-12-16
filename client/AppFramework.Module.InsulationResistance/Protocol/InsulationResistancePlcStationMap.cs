namespace AppFramework.Module.InsulationResistance.Protocol;

/// <summary>绝缘电阻模块按 PLC 工位号写死的通讯映射（与 PLC 现场确认后直接维护代码，不开放设置）。</summary>
public sealed record InsulationResistancePlcStationConfig(
    int PlcStationNumber,
    int AddressStart,
    string HeartbeatReadAddress,
    string HeartbeatWriteAddress,
    int HeartbeatPeriodMs,
    int HeartbeatTimeoutMs);

public static class InsulationResistancePlcStationMap
{
    public const int DefaultHeartbeatPeriodMs = 1000;
    public const int DefaultHeartbeatTimeoutMs = 3000;

    /// <summary>
    /// 映射表：PLC 工位号 1/2 各一段固定地址块。心跳地址待现场与 PLC 确认后填入，
    /// 留空表示禁用模块内部心跳。三个模块各自独立维护本表。
    /// </summary>
    public static IReadOnlyList<InsulationResistancePlcStationConfig> Stations { get; } =
    [
        new(1, 300, string.Empty, string.Empty, DefaultHeartbeatPeriodMs, DefaultHeartbeatTimeoutMs),
        new(2, 500, string.Empty, string.Empty, DefaultHeartbeatPeriodMs, DefaultHeartbeatTimeoutMs)
    ];

    /// <summary>按 PLC 工位号取映射；0 或超出映射范围时回退到第一个有效映射（工位 1）。</summary>
    public static InsulationResistancePlcStationConfig Resolve(int plcStationNumber) =>
        Stations.FirstOrDefault(s => s.PlcStationNumber == plcStationNumber) ?? Stations[0];
}
