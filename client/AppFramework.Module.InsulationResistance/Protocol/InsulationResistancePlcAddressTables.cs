using System.Collections.Concurrent;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Protocol;

/// <summary>
/// 按工位发布 PLC 地址权限表，供 PLC 设备功能页按工位号取表调试。
/// 地址块基址来自模块内按 PLC 工位号写死的映射（InsulationResistancePlcStationMap），
/// 工位上下文装配或换绑 PLC 时按实际绑定的 PLC 类型发布；未发布时返回空表。
/// </summary>
public static class InsulationResistancePlcAddressTables
{
    private static readonly ConcurrentDictionary<int, IPlcAddressTable> Tables = new();

    /// <summary>按工位号同时作为 PLC 工位号解析映射并发布地址表。</summary>
    public static void Publish(int stationNumber, InsulationResistanceStationSection settings, string? plcTypeId) =>
        Publish(stationNumber, stationNumber, settings, plcTypeId);

    /// <summary>按运行时工位键发布地址表，地址块基址按实际 PLC 工位号映射解析。</summary>
    public static void Publish(int stationNumber, int plcStationNumber, InsulationResistanceStationSection settings, string? plcTypeId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int addressStart = InsulationResistancePlcStationMap.Resolve(plcStationNumber).AddressStart;

        List<HardwareAddressPoint> points = [];
        foreach (InsulationResistanceSubStation sub in settings.SubStations.Where(s => s.Enabled))
        {
            string prefix = string.IsNullOrWhiteSpace(sub.Name) ? $"S{plcStationNumber}" : sub.Name;
            points.Add(new HardwareAddressPoint(
                $"{prefix}.RequestWord",
                PlcAddressFormat.Word(plcTypeId, addressStart, InsulationResistanceAddressTable.StartRequestWordOffset),
                AddressAccess.Read,
                AddressKind.UInt16,
                "RT_Addr_StartRequest"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.AckWord",
                PlcAddressFormat.Word(plcTypeId, addressStart, InsulationResistanceAddressTable.AckWordOffset),
                AddressAccess.ReadWrite,
                AddressKind.UInt16,
                "RT_Addr_AckWord"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultWord",
                PlcAddressFormat.Word(plcTypeId, addressStart, InsulationResistanceAddressTable.ResultWordOffset),
                AddressAccess.Write,
                AddressKind.UInt16,
                "RT_Addr_ResultWord"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ValidationFailWord",
                PlcAddressFormat.Word(plcTypeId, addressStart, InsulationResistanceAddressTable.ValidationFailWordOffset),
                AddressAccess.Write,
                AddressKind.UInt16,
                "RT_Addr_ValidationFail"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.Barcode",
                PlcAddressFormat.Word(plcTypeId, addressStart, InsulationResistanceAddressTable.BarcodeWordOffset),
                AddressAccess.Read,
                AddressKind.String,
                "RT_Addr_Barcode"));
        }

        Tables[stationNumber] = new PlcAddressTable(points);
    }

    /// <summary>取该工位已发布的地址表；未发布时返回空表。</summary>
    public static IPlcAddressTable Create(int stationNumber) =>
        Tables.TryGetValue(stationNumber, out IPlcAddressTable? table) ? table : new PlcAddressTable([]);
}
