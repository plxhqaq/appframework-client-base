using System.Collections.Concurrent;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Protocol;

/// <summary>
/// 按工位发布 PLC 地址权限表，供 PLC 设备功能页按工位号取表调试。
/// <para>
/// 描述符的 <c>AddressTableFactory</c> 只能拿到工位号，而本模块的地址来自工位配置里每个子站的
/// <c>AddressStart</c>，无法由工位号推导；因此由工位上下文在装配时按实际配置发布，
/// 未发布（工位尚未装配）时返回空表，功能页显示为无可读写地址。
/// </para>
/// </summary>
public static class InternalResistancePlcAddressTables
{
    private static readonly ConcurrentDictionary<int, IPlcAddressTable> Tables = new();

    /// <summary>按工位配置与实际绑定的 PLC 类型发布该工位的地址权限表（PLC 解析或换绑时调用）。</summary>
    public static void Publish(int stationNumber, InternalResistanceStationSection settings, string? plcTypeId)
    {
        ArgumentNullException.ThrowIfNull(settings);

        List<HardwareAddressPoint> points = [];
        foreach (InternalResistanceSubStation sub in settings.SubStations.Where(s => s.Enabled))
        {
            string prefix = string.IsNullOrWhiteSpace(sub.Name) ? $"S{sub.AddressStart}" : sub.Name;
            points.Add(new HardwareAddressPoint(
                $"{prefix}.RequestWord",
                PlcAddressFormat.Word(plcTypeId, sub.AddressStart, InternalResistanceAddressTable.StartRequestWordOffset),
                AddressAccess.Read,
                AddressKind.UInt16,
                "IR_Addr_StartRequest"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.AckWord",
                PlcAddressFormat.Word(plcTypeId, sub.AddressStart, InternalResistanceAddressTable.AckWordOffset),
                AddressAccess.ReadWrite,
                AddressKind.UInt16,
                "IR_Addr_AckWord"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ResultWord",
                PlcAddressFormat.Word(plcTypeId, sub.AddressStart, InternalResistanceAddressTable.ResultWordOffset),
                AddressAccess.Write,
                AddressKind.UInt16,
                "IR_Addr_ResultWord"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.ValidationFailWord",
                PlcAddressFormat.Word(plcTypeId, sub.AddressStart, InternalResistanceAddressTable.ValidationFailWordOffset),
                AddressAccess.Write,
                AddressKind.UInt16,
                "IR_Addr_ValidationFail"));
            points.Add(new HardwareAddressPoint(
                $"{prefix}.Barcode",
                PlcAddressFormat.Word(plcTypeId, sub.AddressStart, InternalResistanceAddressTable.BarcodeWordOffset),
                AddressAccess.Read,
                AddressKind.String,
                "IR_Addr_Barcode"));
        }

        Tables[stationNumber] = new PlcAddressTable(points);
    }

    /// <summary>取该工位已发布的地址表；未发布时返回空表。</summary>
    public static IPlcAddressTable Create(int stationNumber) =>
        Tables.TryGetValue(stationNumber, out IPlcAddressTable? table) ? table : new PlcAddressTable([]);
}
