using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Protocol;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class CapacitancePlcPointTableTests
{
    [Fact]
    public void StationMap_UsesConfirmedDm9PointTableAddresses()
    {
        CapacitancePlcStationConfig station1 = CapacitancePlcStationMap.Resolve(1);
        Assert.Equal(new CapacitancePlcSignalAddress(901, 0), station1.Trigger);
        Assert.Equal(new CapacitancePlcSignalAddress(901, 1), station1.ResultReceived);
        Assert.Equal(320, station1.BarcodeWord);
        Assert.Equal(new CapacitancePlcSignalAddress(910, 0), station1.TestComplete);
        Assert.Equal(new CapacitancePlcSignalAddress(910, 1), station1.TriggerReply);
        Assert.Equal(new CapacitancePlcSignalAddress(913, 0), station1.ResultOk);
        Assert.Equal(new CapacitancePlcSignalAddress(913, 1), station1.ResultNg);
        Assert.Equal((ushort)0x0001, station1.Trigger.Mask);
        Assert.Equal((ushort)0x0002, station1.ResultReceived.Mask);

        CapacitancePlcStationConfig station2 = CapacitancePlcStationMap.Resolve(2);
        Assert.Equal(new CapacitancePlcSignalAddress(902, 0), station2.Trigger);
        Assert.Equal(new CapacitancePlcSignalAddress(902, 1), station2.ResultReceived);
        Assert.Equal(340, station2.BarcodeWord);
        Assert.Equal(new CapacitancePlcSignalAddress(911, 0), station2.TestComplete);
        Assert.Equal(new CapacitancePlcSignalAddress(911, 1), station2.TriggerReply);
        Assert.Equal(new CapacitancePlcSignalAddress(914, 0), station2.ResultOk);
        Assert.Equal(new CapacitancePlcSignalAddress(914, 1), station2.ResultNg);
    }

    [Fact]
    public void AddressTable_ForStationTwo_UsesDm9PointTableBitsWithoutHeartbeat()
    {
        IReadOnlyList<CapacitanceAddressEntry> points =
            CapacitanceAddressTable.ForStation(2, HardwareDeviceTypes.KeyenceMc);

        AssertBit(points, "Trigger", "DM902", 0);
        AssertBit(points, "ResultReceived", "DM902", 1);
        Assert.Equal(new CapacitanceAddressEntry("Barcode", "RT_Addr_Barcode", "DM340", "string24"),
            points.Single(p => p.Key == "Barcode"));
        AssertBit(points, "TestComplete", "DM911", 0);
        AssertBit(points, "TriggerReply", "DM911", 1);
        AssertBit(points, "ResultOk", "DM914", 0);
        AssertBit(points, "ResultNg", "DM914", 1);
        Assert.Equal(7, points.Count);
        Assert.DoesNotContain(points, p => p.Key.Contains("Heartbeat", StringComparison.Ordinal));
    }

    [Fact]
    public void Publish_EmitsDm9PointTableAddressesWithoutModuleHeartbeat()
    {
        CapacitancePlcAddressTables.Publish(1, 1, new CapacitanceStationSection(), HardwareDeviceTypes.KeyenceMc);
        IPlcAddressTable table = CapacitancePlcAddressTables.Create(1);

        AssertPoint(table, "工位1.Trigger", "DM901.0", AddressAccess.Read, AddressKind.Bool, "RT_Addr_Trigger");
        AssertPoint(table, "工位1.ResultReceived", "DM901.1", AddressAccess.Read, AddressKind.Bool, "RT_Addr_ResultReceived");
        AssertPoint(table, "工位1.TestComplete", "DM910.0", AddressAccess.ReadWrite, AddressKind.Bool, "RT_Addr_TestComplete");
        AssertPoint(table, "工位1.TriggerReply", "DM910.1", AddressAccess.ReadWrite, AddressKind.Bool, "RT_Addr_TriggerReply");
        AssertPoint(table, "工位1.ResultOk", "DM913.0", AddressAccess.Write, AddressKind.Bool, "RT_Addr_ResultOk");
        AssertPoint(table, "工位1.ResultNg", "DM913.1", AddressAccess.Write, AddressKind.Bool, "RT_Addr_ResultNg");
        AssertPoint(table, "工位1.Barcode", "DM320", AddressAccess.Read, AddressKind.String, "RT_Addr_Barcode");
        Assert.False(table.TryResolve("S1.HeartbeatRead", out _));
        Assert.False(table.TryResolve("S1.HeartbeatWrite", out _));
        Assert.False(table.TryResolve("S1.HeartbeatFlow", out _));

        CapacitancePlcAddressTables.Publish(1, 2, new CapacitanceStationSection(), HardwareDeviceTypes.ModbusTcp);
        IPlcAddressTable modbus = CapacitancePlcAddressTables.Create(1);
        AssertPoint(modbus, "工位1.Trigger", "902.0", AddressAccess.Read, AddressKind.Bool, "RT_Addr_Trigger");
        AssertPoint(modbus, "工位1.TestComplete", "911.0", AddressAccess.ReadWrite, AddressKind.Bool, "RT_Addr_TestComplete");
        AssertPoint(modbus, "工位1.ResultNg", "914.1", AddressAccess.Write, AddressKind.Bool, "RT_Addr_ResultNg");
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
        IReadOnlyList<CapacitanceAddressEntry> entries, string key, string address, int bit)
    {
        CapacitanceAddressEntry entry = entries.Single(p => p.Key == key);
        Assert.Equal(address, entry.Address);
        Assert.Equal("bit", entry.DataType);
        Assert.Equal(bit, entry.BitIndex!.Value);
    }
}
