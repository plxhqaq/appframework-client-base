using System.Collections.Concurrent;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>
/// 按工位发布 PLC 地址权限表，供 PLC 设备功能页按工位号取表调试。
/// 地址来自模块内按 PLC 工位号写死的点位表映射（InternalResistancePlcStationMap），
/// 工位上下文装配或换绑 PLC 时按实际绑定的 PLC 类型发布；未发布时返回空表。
/// </summary>
public static class InternalResistancePlcAddressTables
{
    private static readonly ConcurrentDictionary<int, IPlcAddressTable> Tables = new();

    /// <summary>按工位号同时作为 PLC 工位号解析映射并发布地址表。</summary>
    public static void Publish(int stationNumber, InternalResistanceStationSection settings, string? plcTypeId) =>
        Publish(stationNumber, stationNumber, settings, plcTypeId);

    /// <summary>按运行时工位键发布地址表，地址按实际 PLC 工位号映射解析。</summary>
    public static void Publish(int stationNumber, int plcStationNumber, InternalResistanceStationSection settings, string? plcTypeId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        InternalResistancePlcStationConfig config = InternalResistancePlcStationMap.Resolve(plcStationNumber);

        List<HardwareAddressPoint> points = [];
        foreach (InternalResistanceSubStation sub in settings.SubStations.Where(s => s.Enabled))
        {
            string prefix = string.IsNullOrWhiteSpace(sub.Name) ? $"S{plcStationNumber}" : sub.Name;
            points.Add(new HardwareAddressPoint(
                $"{prefix}.Trigger",
                PlcAddressFormat.WordBit(plcTypeId, config.Trigger.Word, config.Trigger.Bit),
                AddressAccess.Read,
                AddressKind.Bool,
                "IR_Addr_Trigger"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultReceived",
                PlcAddressFormat.WordBit(plcTypeId, config.ResultReceived.Word, config.ResultReceived.Bit),
                AddressAccess.Read,
                AddressKind.Bool,
                "IR_Addr_ResultReceived"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.TestComplete",
                PlcAddressFormat.WordBit(plcTypeId, config.TestComplete.Word, config.TestComplete.Bit),
                AddressAccess.ReadWrite,
                AddressKind.Bool,
                "IR_Addr_TestComplete"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.TriggerReply",
                PlcAddressFormat.WordBit(plcTypeId, config.TriggerReply.Word, config.TriggerReply.Bit),
                AddressAccess.ReadWrite,
                AddressKind.Bool,
                "IR_Addr_TriggerReply"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultOk",
                PlcAddressFormat.WordBit(plcTypeId, config.ResultOk.Word, config.ResultOk.Bit),
                AddressAccess.Write,
                AddressKind.Bool,
                "IR_Addr_ResultOk"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultNg",
                PlcAddressFormat.WordBit(plcTypeId, config.ResultNg.Word, config.ResultNg.Bit),
                AddressAccess.Write,
                AddressKind.Bool,
                "IR_Addr_ResultNg"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.Barcode",
                InternalResistanceAddressTable.Word(plcTypeId, config.BarcodeWord),
                AddressAccess.Read,
                AddressKind.String,
                "IR_Addr_Barcode"));
        }
        string stationPrefix = $"S{plcStationNumber}";
        points.Add(new HardwareAddressPoint(
            $"{stationPrefix}.HeartbeatRead",
            InternalResistanceAddressTable.Word(plcTypeId, config.HeartbeatReadWord),
            AddressAccess.Read,
            AddressKind.UInt16,
            "IR_Addr_HeartbeatRead"));
        points.Add(new HardwareAddressPoint(
            $"{stationPrefix}.HeartbeatWrite",
            InternalResistanceAddressTable.Word(plcTypeId, config.HeartbeatWriteWord),
            AddressAccess.ReadWrite,
            AddressKind.UInt16,
            "IR_Addr_HeartbeatWrite"));
        points.Add(new HardwareAddressPoint(
            $"{stationPrefix}.HeartbeatFlow",
            InternalResistanceAddressTable.Word(plcTypeId, config.HeartbeatFlowWord),
            AddressAccess.ReadWrite,
            AddressKind.UInt16,
            "IR_Addr_HeartbeatFlow"));

        Tables[stationNumber] = new PlcAddressTable(points);
    }

    /// <summary>取该工位已发布的地址表；未发布时返回空表。</summary>
    public static IPlcAddressTable Create(int stationNumber) =>
        Tables.TryGetValue(stationNumber, out IPlcAddressTable? table) ? table : new PlcAddressTable([]);
}
