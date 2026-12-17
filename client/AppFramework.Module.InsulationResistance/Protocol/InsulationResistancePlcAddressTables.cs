using System.Collections.Concurrent;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Protocol;

/// <summary>
/// 按工位发布 PLC 地址权限表，供 PLC 设备功能页按工位号取表调试。
/// 地址来自模块内按 PLC 工位号写死的点位表映射（InsulationResistancePlcStationMap），
/// 工位上下文装配或换绑 PLC 时按实际绑定的 PLC 类型发布；未发布时返回空表。
/// </summary>
public static class InsulationResistancePlcAddressTables
{
    private static readonly ConcurrentDictionary<int, IPlcAddressTable> Tables = new();

    /// <summary>按工位号同时作为 PLC 工位号解析映射并发布地址表。</summary>
    public static void Publish(int stationNumber, InsulationResistanceStationSection settings, string? plcTypeId) =>
        Publish(stationNumber, stationNumber, settings, plcTypeId);

    /// <summary>按运行时工位键发布地址表，地址按实际 PLC 工位号映射解析。</summary>
    public static void Publish(int stationNumber, int plcStationNumber, InsulationResistanceStationSection settings, string? plcTypeId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        InsulationResistancePlcStationConfig config = InsulationResistancePlcStationMap.Resolve(plcStationNumber);

        List<HardwareAddressPoint> points = [];
        foreach (InsulationResistanceSubStation sub in settings.SubStations.Where(s => s.Enabled))
        {
            string prefix = string.IsNullOrWhiteSpace(sub.Name) ? $"S{plcStationNumber}" : sub.Name;
            points.Add(new HardwareAddressPoint(
                $"{prefix}.Trigger",
                PlcAddressFormat.WordBit(plcTypeId, config.Trigger.Word, config.Trigger.Bit),
                AddressAccess.Read,
                AddressKind.Bool,
                "RT_Addr_Trigger"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultReceived",
                PlcAddressFormat.WordBit(plcTypeId, config.ResultReceived.Word, config.ResultReceived.Bit),
                AddressAccess.Read,
                AddressKind.Bool,
                "RT_Addr_ResultReceived"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.TestComplete",
                PlcAddressFormat.WordBit(plcTypeId, config.TestComplete.Word, config.TestComplete.Bit),
                AddressAccess.ReadWrite,
                AddressKind.Bool,
                "RT_Addr_TestComplete"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.TriggerReply",
                PlcAddressFormat.WordBit(plcTypeId, config.TriggerReply.Word, config.TriggerReply.Bit),
                AddressAccess.ReadWrite,
                AddressKind.Bool,
                "RT_Addr_TriggerReply"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultOk",
                PlcAddressFormat.WordBit(plcTypeId, config.ResultOk.Word, config.ResultOk.Bit),
                AddressAccess.Write,
                AddressKind.Bool,
                "RT_Addr_ResultOk"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultNg",
                PlcAddressFormat.WordBit(plcTypeId, config.ResultNg.Word, config.ResultNg.Bit),
                AddressAccess.Write,
                AddressKind.Bool,
                "RT_Addr_ResultNg"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.Barcode",
                InsulationResistanceAddressTable.Word(plcTypeId, config.BarcodeWord),
                AddressAccess.Read,
                AddressKind.String,
                "RT_Addr_Barcode"));
        }
        string stationPrefix = $"S{plcStationNumber}";
        points.Add(new HardwareAddressPoint(
            $"{stationPrefix}.HeartbeatRead",
            InsulationResistanceAddressTable.Word(plcTypeId, config.HeartbeatReadWord),
            AddressAccess.Read,
            AddressKind.UInt16,
            "RT_Addr_HeartbeatRead"));
        points.Add(new HardwareAddressPoint(
            $"{stationPrefix}.HeartbeatWrite",
            InsulationResistanceAddressTable.Word(plcTypeId, config.HeartbeatWriteWord),
            AddressAccess.ReadWrite,
            AddressKind.UInt16,
            "RT_Addr_HeartbeatWrite"));
        points.Add(new HardwareAddressPoint(
            $"{stationPrefix}.HeartbeatFlow",
            InsulationResistanceAddressTable.Word(plcTypeId, config.HeartbeatFlowWord),
            AddressAccess.ReadWrite,
            AddressKind.UInt16,
            "RT_Addr_HeartbeatFlow"));

        Tables[stationNumber] = new PlcAddressTable(points);
    }

    /// <summary>取该工位已发布的地址表；未发布时返回空表。</summary>
    public static IPlcAddressTable Create(int stationNumber) =>
        Tables.TryGetValue(stationNumber, out IPlcAddressTable? table) ? table : new PlcAddressTable([]);
}
