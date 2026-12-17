using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Module.InsulationResistance.Protocol;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistancePlcPointTableTests
{
    [Fact]
    public void StationMap_UsesElectronicTestPointTablePlaceholders()
    {
        InsulationResistancePlcStationConfig station1 = InsulationResistancePlcStationMap.Resolve(1);
        Assert.Equal(new InsulationResistancePlcSignalAddress(301, 0), station1.Trigger);
        Assert.Equal(new InsulationResistancePlcSignalAddress(301, 1), station1.ResultReceived);
        Assert.Equal(320, station1.BarcodeWord);
        Assert.Equal(new InsulationResistancePlcSignalAddress(310, 0), station1.TestComplete);
        Assert.Equal(new InsulationResistancePlcSignalAddress(310, 1), station1.TriggerReply);
        Assert.Equal(new InsulationResistancePlcSignalAddress(313, 0), station1.ResultOk);
        Assert.Equal(new InsulationResistancePlcSignalAddress(313, 1), station1.ResultNg);
        Assert.Equal((ushort)0x0001, station1.Trigger.Mask);
        Assert.Equal((ushort)0x0002, station1.ResultReceived.Mask);

        InsulationResistancePlcStationConfig station2 = InsulationResistancePlcStationMap.Resolve(2);
        Assert.Equal(new InsulationResistancePlcSignalAddress(302, 0), station2.Trigger);
        Assert.Equal(new InsulationResistancePlcSignalAddress(302, 1), station2.ResultReceived);
        Assert.Equal(340, station2.BarcodeWord);
        Assert.Equal(new InsulationResistancePlcSignalAddress(311, 0), station2.TestComplete);
        Assert.Equal(new InsulationResistancePlcSignalAddress(311, 1), station2.TriggerReply);
        Assert.Equal(new InsulationResistancePlcSignalAddress(314, 0), station2.ResultOk);
        Assert.Equal(new InsulationResistancePlcSignalAddress(314, 1), station2.ResultNg);

        Assert.Equal(3000, station1.HeartbeatReadWord);
        Assert.Equal(3002, station1.HeartbeatWriteWord);
        Assert.Equal(3008, station1.HeartbeatFlowWord);
        Assert.Equal(station1.HeartbeatReadWord, station2.HeartbeatReadWord);
        Assert.Equal(station1.HeartbeatWriteWord, station2.HeartbeatWriteWord);
        Assert.Equal(station1.HeartbeatFlowWord, station2.HeartbeatFlowWord);
    }

    [Fact]
    public void AddressTable_ForStationTwo_UsesPointTableBits()
    {
        IReadOnlyList<InsulationResistanceAddressEntry> points =
            InsulationResistanceAddressTable.ForStation(2, HardwareDeviceTypes.KeyenceMc);

        AssertBit(points, "Trigger", "DM302", 0);
        AssertBit(points, "ResultReceived", "DM302", 1);
        Assert.Equal(new InsulationResistanceAddressEntry("Barcode", "RT_Addr_Barcode", "DM340", "string24"),
            points.Single(p => p.Key == "Barcode"));
        AssertBit(points, "TestComplete", "DM311", 0);
        AssertBit(points, "TriggerReply", "DM311", 1);
        AssertBit(points, "ResultOk", "DM314", 0);
        AssertBit(points, "ResultNg", "DM314", 1);
        Assert.Equal("DM3000", points.Single(p => p.Key == "HeartbeatRead").Address);
        Assert.Equal("DM3002", points.Single(p => p.Key == "HeartbeatWrite").Address);
        Assert.Equal("DM3008", points.Single(p => p.Key == "HeartbeatFlow").Address);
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
