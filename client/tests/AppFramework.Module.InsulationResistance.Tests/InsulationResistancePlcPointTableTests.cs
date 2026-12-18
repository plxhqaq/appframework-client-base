using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Protocol;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistancePlcPointTableTests
{
    [Fact]
    public void StationMap_UsesConfirmedDm8PointTableAddresses()
    {
        InsulationResistancePlcStationConfig station1 = InsulationResistancePlcStationMap.Resolve(1);
        Assert.Equal(new InsulationResistancePlcSignalAddress(801, 0), station1.Trigger);
        Assert.Equal(new InsulationResistancePlcSignalAddress(801, 1), station1.ResultReceived);
        Assert.Equal(320, station1.BarcodeWord);
        Assert.Equal(new InsulationResistancePlcSignalAddress(810, 0), station1.TestComplete);
        Assert.Equal(new InsulationResistancePlcSignalAddress(810, 1), station1.TriggerReply);
        Assert.Equal(new InsulationResistancePlcSignalAddress(813, 0), station1.ResultOk);
        Assert.Equal(new InsulationResistancePlcSignalAddress(813, 1), station1.ResultNg);
        Assert.Equal((ushort)0x0001, station1.Trigger.Mask);
        Assert.Equal((ushort)0x0002, station1.ResultReceived.Mask);

        InsulationResistancePlcStationConfig station2 = InsulationResistancePlcStationMap.Resolve(2);
        Assert.Equal(new InsulationResistancePlcSignalAddress(802, 0), station2.Trigger);
        Assert.Equal(new InsulationResistancePlcSignalAddress(802, 1), station2.ResultReceived);
        Assert.Equal(340, station2.BarcodeWord);
        Assert.Equal(new InsulationResistancePlcSignalAddress(811, 0), station2.TestComplete);
        Assert.Equal(new InsulationResistancePlcSignalAddress(811, 1), station2.TriggerReply);
        Assert.Equal(new InsulationResistancePlcSignalAddress(814, 0), station2.ResultOk);
        Assert.Equal(new InsulationResistancePlcSignalAddress(814, 1), station2.ResultNg);
    }

    [Fact]
    public void AddressTable_ForStationTwo_UsesDm8PointTableBitsWithoutHeartbeat()
    {
        IReadOnlyList<InsulationResistanceAddressEntry> points =
            InsulationResistanceAddressTable.ForStation(2, HardwareDeviceTypes.KeyenceMc);

        AssertBit(points, "Trigger", "DM802", 0);
        AssertBit(points, "ResultReceived", "DM802", 1);
        Assert.Equal(new InsulationResistanceAddressEntry("Barcode", "RT_Addr_Barcode", "DM340", "string24"),
            points.Single(p => p.Key == "Barcode"));
        AssertBit(points, "TestComplete", "DM811", 0);
        AssertBit(points, "TriggerReply", "DM811", 1);
        AssertBit(points, "ResultOk", "DM814", 0);
        AssertBit(points, "ResultNg", "DM814", 1);
        Assert.Equal(7, points.Count);
        Assert.DoesNotContain(points, p => p.Key.Contains("Heartbeat", StringComparison.Ordinal));
    }

    [Fact]
    public void Publish_EmitsDm8PointTableAddressesWithoutModuleHeartbeat()
    {
        InsulationResistancePlcAddressTables.Publish(1, 1, new InsulationResistanceStationSection(),
            HardwareDeviceTypes.KeyenceMc);
        IPlcAddressTable table = InsulationResistancePlcAddressTables.Create(1);

        AssertPoint(table, "工位1.Trigger", "DM801.0", AddressAccess.Read, AddressKind.Bool, "RT_Addr_Trigger");
        AssertPoint(table, "工位1.ResultReceived", "DM801.1", AddressAccess.Read, AddressKind.Bool, "RT_Addr_ResultReceived");
        AssertPoint(table, "工位1.TestComplete", "DM810.0", AddressAccess.ReadWrite, AddressKind.Bool, "RT_Addr_TestComplete");
        AssertPoint(table, "工位1.TriggerReply", "DM810.1", AddressAccess.ReadWrite, AddressKind.Bool, "RT_Addr_TriggerReply");
        AssertPoint(table, "工位1.ResultOk", "DM813.0", AddressAccess.Write, AddressKind.Bool, "RT_Addr_ResultOk");
        AssertPoint(table, "工位1.ResultNg", "DM813.1", AddressAccess.Write, AddressKind.Bool, "RT_Addr_ResultNg");
        AssertPoint(table, "工位1.Barcode", "DM320", AddressAccess.Read, AddressKind.String, "RT_Addr_Barcode");
        Assert.False(table.TryResolve("S1.HeartbeatRead", out _));
        Assert.False(table.TryResolve("S1.HeartbeatWrite", out _));
        Assert.False(table.TryResolve("S1.HeartbeatFlow", out _));

        InsulationResistancePlcAddressTables.Publish(1, 2, new InsulationResistanceStationSection(),
            HardwareDeviceTypes.ModbusTcp);
        IPlcAddressTable modbus = InsulationResistancePlcAddressTables.Create(1);
        AssertPoint(modbus, "工位1.Trigger", "802.0", AddressAccess.Read, AddressKind.Bool, "RT_Addr_Trigger");
        AssertPoint(modbus, "工位1.TestComplete", "811.0", AddressAccess.ReadWrite, AddressKind.Bool, "RT_Addr_TestComplete");
        AssertPoint(modbus, "工位1.ResultNg", "814.1", AddressAccess.Write, AddressKind.Bool, "RT_Addr_ResultNg");
    }

    private static void AssertPoint(IPlcAddressTable table, string key, string address,
        AddressAccess access, AddressKind kind, string descriptionKey)
    {
        Assert.True(table.TryResolve(key, out HardwareAddressPoint point), key);
        Assert.Equal(address, point.Address.PhysicalAddress);
        Assert.Equal(access, point.Address.Access);
        Assert.Equal(kind, point.Address.Kind);
        Assert.Equal(descriptionKey, point.Address.DescriptionKey);
    }

    private static void AssertBit(
        IReadOnlyList<InsulationResistanceAddressEntry> entries, string key, string address, int bit)
    {
        InsulationResistanceAddressEntry entry = entries.Single(p => p.Key == key);
        Assert.Equal(address, entry.Address);
        Assert.Equal("bit", entry.DataType);
        Assert.Equal(bit, entry.BitIndex!.Value);
    }
}
