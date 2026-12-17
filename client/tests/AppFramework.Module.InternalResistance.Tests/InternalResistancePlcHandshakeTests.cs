using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistancePlcHandshakeTests
{
    [Fact]
    public void StationMap_MatchesPointTablePlaceholders()
    {
        InternalResistancePlcStationConfig station1 = InternalResistancePlcStationMap.Resolve(1);
        Assert.Equal(new(301, 0), station1.Trigger);
        Assert.Equal(new(301, 1), station1.ResultReceived);
        Assert.Equal(320, station1.BarcodeWord);
        Assert.Equal(new(310, 0), station1.TestComplete);
        Assert.Equal(new(310, 1), station1.TriggerReply);
        Assert.Equal(new(313, 0), station1.ResultOk);
        Assert.Equal(new(313, 1), station1.ResultNg);

        InternalResistancePlcStationConfig station2 = InternalResistancePlcStationMap.Resolve(2);
        Assert.Equal(new(302, 0), station2.Trigger);
        Assert.Equal(new(302, 1), station2.ResultReceived);
        Assert.Equal(340, station2.BarcodeWord);
        Assert.Equal(new(311, 0), station2.TestComplete);
        Assert.Equal(new(311, 1), station2.TriggerReply);
        Assert.Equal(new(314, 0), station2.ResultOk);
        Assert.Equal(new(314, 1), station2.ResultNg);

        Assert.Equal(3000, station1.HeartbeatReadWord);
        Assert.Equal(3002, station1.HeartbeatWriteWord);
        Assert.Equal(3008, station1.HeartbeatFlowWord);
        Assert.Equal(station1.HeartbeatReadWord, station2.HeartbeatReadWord);
        Assert.Equal(station1.HeartbeatWriteWord, station2.HeartbeatWriteWord);
        Assert.Equal(station1.HeartbeatFlowWord, station2.HeartbeatFlowWord);
    }

    [Fact]
    public async Task ReadAsync_MapsBitsAndWordAddresses()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 0b11;
        plc.Words["DM310"] = 2;
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 1);

        InternalResistancePlcSnapshot snapshot = await handshake.ReadAsync(CancellationToken.None);

        Assert.True(snapshot.StartRequest);
        Assert.True(snapshot.ResetRequest);
        Assert.Equal(2, snapshot.AckWord);
        Assert.Equal(new[] { "DM301", "DM310" }, plc.ReadWords);
    }

    [Fact]
    public async Task ReadAsync_UsesStationTwoPointTableAddresses()
    {
        FakeWordAccess plc = new();
        plc.Words["DM302"] = 1;
        plc.Words["DM311"] = 2;
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 2);

        InternalResistancePlcSnapshot snapshot = await handshake.ReadAsync();

        Assert.True(snapshot.StartRequest);
        Assert.False(snapshot.ResetRequest);
        Assert.Equal(2, snapshot.AckWord);
        Assert.Equal(new[] { "DM302", "DM311" }, plc.ReadWords);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(2, true, false)]
    [InlineData(3, false, false)]
    [InlineData(4, false, false)]
    [InlineData(65535, false, false)]
    public async Task ReadAsync_AckReadsConfiguredBitsAndIgnoresOtherBits(ushort ack, bool busy, bool ready)
    {
        FakeWordAccess plc = new();
        plc.Words["DM310"] = ack;
        InternalResistancePlcSnapshot snapshot = await InternalResistancePlcHandshake.CreateForStation(plc, 1).ReadAsync();
        Assert.Equal((ushort)(ack & 0b11), snapshot.AckWord);
        Assert.Equal(busy, snapshot.IsBusy);
        Assert.Equal(ready, snapshot.IsResultReady);
        Assert.Equal((ack & 0b11) != 0b11, snapshot.IsValidAck);
    }

    [Fact]
    public async Task ReadBarcode_RemovesEmbeddedControlsAndWhitespaceAndLimits24Characters()
    {
        FakeWordAccess plc = new();
        plc.Strings["DM320"] = " A\tB\nC\0DＥＦ ";
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 1);
        Assert.Equal("ABCDＥＦ", await handshake.ReadBarcodeAsync(24));
        Assert.Equal(24, plc.LastStringLength);
    }

    [Fact]
    public async Task ReadBarcode_StationTwoUsesDm340()
    {
        FakeWordAccess plc = new();
        plc.Strings["DM340"] = "SN-RIGHT";
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 2);

        Assert.Equal("SN-RIGHT", await handshake.ReadBarcodeAsync(24));
    }

    [Fact]
    public async Task ReadAsync_NoBits_ReturnsIdleSnapshot()
    {
        FakeWordAccess plc = new();
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 1);

        InternalResistancePlcSnapshot snapshot = await handshake.ReadAsync(CancellationToken.None);

        Assert.False(snapshot.StartRequest);
        Assert.False(snapshot.ResetRequest);
        Assert.Equal(0, snapshot.AckWord);
    }

    [Fact]
    public async Task WriteAckAndResult_UseStationTwoPointTableAddresses()
    {
        FakeWordAccess plc = new();
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 2);

        await handshake.WriteAckAsync(InternalResistanceAddressTable.AckResultReady, CancellationToken.None);
        await handshake.WriteResultAsync(InternalResistanceAddressTable.ResultNg, CancellationToken.None);

        Assert.Equal(1, plc.Words["DM311"]);
        Assert.Equal(2, plc.Words["DM314"]);
    }

    [Fact]
    public async Task ValidationFail_WritesNgResultBit_WithoutTouchingStationTwoResultWord()
    {
        FakeWordAccess plc = new();
        plc.Words["DM314"] = 0b0100;
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 1);

        await handshake.WriteValidationFailAsync(CancellationToken.None);
        Assert.Equal(InternalResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal((ushort)0b0100, plc.Words["DM314"]);

        await handshake.ClearValidationFailAsync(CancellationToken.None);
        Assert.Equal(InternalResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal((ushort)0b0100, plc.Words["DM314"]);
    }

    [Fact]
    public async Task WriteAckAndResult_PreserveOtherBitsInSameWord()
    {
        FakeWordAccess plc = new();
        plc.Words["DM310"] = 0b1010_0000;
        plc.Words["DM313"] = 0b1010_0100;
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 1);

        await handshake.WriteAckAsync(InternalResistanceAddressTable.AckTesting);
        Assert.Equal((ushort)0b1010_0010, plc.Words["DM310"]);

        await handshake.WriteResultAsync(InternalResistanceAddressTable.ResultOk);
        Assert.Equal((ushort)0b1010_0101, plc.Words["DM313"]);

        await handshake.WriteAckAsync(InternalResistanceAddressTable.AckResultReady);
        Assert.Equal((ushort)0b1010_0001, plc.Words["DM310"]);

        await handshake.WriteResultAsync(InternalResistanceAddressTable.ResultNg);
        Assert.Equal((ushort)0b1010_0110, plc.Words["DM313"]);
    }

    [Fact]
    public void Publish_EmitsPointTableBitAddressesAndHeartbeatWords()
    {
        InternalResistancePlcAddressTables.Publish(1, 1, new InternalResistanceStationSection(),
            HardwareDeviceTypes.KeyenceMc);
        IPlcAddressTable table = InternalResistancePlcAddressTables.Create(1);

        AssertPoint(table, "工位1.Trigger", "DM301.0", AddressAccess.Read, AddressKind.Bool, "IR_Addr_Trigger");
        AssertPoint(table, "工位1.ResultReceived", "DM301.1", AddressAccess.Read, AddressKind.Bool, "IR_Addr_ResultReceived");
        AssertPoint(table, "工位1.TestComplete", "DM310.0", AddressAccess.ReadWrite, AddressKind.Bool, "IR_Addr_TestComplete");
        AssertPoint(table, "工位1.TriggerReply", "DM310.1", AddressAccess.ReadWrite, AddressKind.Bool, "IR_Addr_TriggerReply");
        AssertPoint(table, "工位1.ResultOk", "DM313.0", AddressAccess.Write, AddressKind.Bool, "IR_Addr_ResultOk");
        AssertPoint(table, "工位1.ResultNg", "DM313.1", AddressAccess.Write, AddressKind.Bool, "IR_Addr_ResultNg");
        AssertPoint(table, "工位1.Barcode", "DM320", AddressAccess.Read, AddressKind.String, "IR_Addr_Barcode");
        AssertPoint(table, "S1.HeartbeatRead", "DM3000", AddressAccess.Read, AddressKind.UInt16, "IR_Addr_HeartbeatRead");
        AssertPoint(table, "S1.HeartbeatWrite", "DM3002", AddressAccess.ReadWrite, AddressKind.UInt16, "IR_Addr_HeartbeatWrite");
        AssertPoint(table, "S1.HeartbeatFlow", "DM3008", AddressAccess.ReadWrite, AddressKind.UInt16, "IR_Addr_HeartbeatFlow");

        InternalResistancePlcAddressTables.Publish(1, 2, new InternalResistanceStationSection(),
            HardwareDeviceTypes.ModbusTcp);
        IPlcAddressTable modbus = InternalResistancePlcAddressTables.Create(1);
        AssertPoint(modbus, "工位1.Trigger", "302.0", AddressAccess.Read, AddressKind.Bool, "IR_Addr_Trigger");
        AssertPoint(modbus, "工位1.TestComplete", "311.0", AddressAccess.ReadWrite, AddressKind.Bool, "IR_Addr_TestComplete");
        AssertPoint(modbus, "工位1.ResultNg", "314.1", AddressAccess.Write, AddressKind.Bool, "IR_Addr_ResultNg");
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

    [Fact]
    public async Task ReadBarcode_TrimsTerminators_AndReturnsEmptyWhenUnset()
    {
        FakeWordAccess plc = new();
        plc.Strings["DM320"] = "SN123\u0000\u0000";
        InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(plc, 1);

        Assert.Equal("SN123", await handshake.ReadBarcodeAsync(InternalResistanceAddressTable.BarcodeCharCount, CancellationToken.None));
        Assert.Equal(InternalResistanceAddressTable.BarcodeCharCount, plc.LastStringLength);

        plc.Strings["DM320"] = "\0\0\0";

        Assert.Equal(string.Empty, await handshake.ReadBarcodeAsync(InternalResistanceAddressTable.BarcodeCharCount, CancellationToken.None));
    }

    [Fact]
    public void AddressTable_BuildsAllPointTableEntries()
    {
        IReadOnlyList<InternalResistanceAddressEntry> points =
            InternalResistanceAddressTable.ForStation(1, HardwareDeviceTypes.KeyenceMc);

        AssertPoint(points, "Trigger", "DM301", 0);
        AssertPoint(points, "ResultReceived", "DM301", 1);
        Assert.Equal(new InternalResistanceAddressEntry("Barcode", "IR_Addr_Barcode", "DM320", "string24"),
            points.Single(p => p.Key == "Barcode"));
        AssertPoint(points, "TestComplete", "DM310", 0);
        AssertPoint(points, "TriggerReply", "DM310", 1);
        AssertPoint(points, "ResultOk", "DM313", 0);
        AssertPoint(points, "ResultNg", "DM313", 1);
        Assert.Equal("DM3000", points.Single(p => p.Key == "HeartbeatRead").Address);
        Assert.Equal("DM3002", points.Single(p => p.Key == "HeartbeatWrite").Address);
        Assert.Equal("DM3008", points.Single(p => p.Key == "HeartbeatFlow").Address);

        static void AssertPoint(IReadOnlyList<InternalResistanceAddressEntry> entries, string key, string address, int bit)
        {
            InternalResistanceAddressEntry entry = entries.Single(p => p.Key == key);
            Assert.Equal(address, entry.Address);
            Assert.Equal("bit", entry.DataType);
            Assert.Equal(bit, entry.BitIndex!.Value);
        }
    }

    [Theory]
    [InlineData(1, "DM301", "DM310", "DM313", "DM320")]
    [InlineData(2, "DM302", "DM311", "DM314", "DM340")]
    [InlineData(0, "DM301", "DM310", "DM313", "DM320")]
    [InlineData(3, "DM301", "DM310", "DM313", "DM320")]
    public void AddressTable_ForStation_ResolvesPointTableAddressesWithFirstEntryFallback(
        int stationNumber, string trigger, string testComplete, string result, string barcode)
    {
        IReadOnlyList<InternalResistanceAddressEntry> points =
            InternalResistanceAddressTable.ForStation(stationNumber, HardwareDeviceTypes.KeyenceMc);

        Assert.Equal(trigger, points.Single(p => p.Key == "Trigger").Address);
        Assert.Equal(testComplete, points.Single(p => p.Key == "TestComplete").Address);
        Assert.Equal(result, points.Single(p => p.Key == "ResultOk").Address);
        Assert.Equal(barcode, points.Single(p => p.Key == "Barcode").Address);
    }

    [Fact]
    public void AddressTable_UsesPlainDecimalForModbus()
    {
        IReadOnlyList<InternalResistanceAddressEntry> points =
            InternalResistanceAddressTable.ForStation(1, HardwareDeviceTypes.ModbusTcp);

        Assert.Equal("301", points.Single(p => p.Key == "Trigger").Address);
        Assert.Equal("320", points.Single(p => p.Key == "Barcode").Address);
        Assert.Equal("3000", points.Single(p => p.Key == "HeartbeatRead").Address);
    }

    private sealed class FakeWordAccess : IPlcWordAccess
    {
        public Dictionary<string, ushort> Words { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);
        public List<string> ReadWords { get; } = [];
        public int LastStringLength { get; private set; }

        public Task<ushort> ReadWordAsync(string address, CancellationToken ct)
        {
            ReadWords.Add(address);
            return Task.FromResult(Words.GetValueOrDefault(address));
        }

        public Task WriteWordAsync(string address, ushort value, CancellationToken ct)
        {
            Words[address] = value;
            return Task.CompletedTask;
        }

        public Task<string> ReadStringAsync(string address, int length, CancellationToken ct)
        {
            LastStringLength = length;
            return Task.FromResult(Strings.GetValueOrDefault(address, string.Empty));
        }
    }
}
