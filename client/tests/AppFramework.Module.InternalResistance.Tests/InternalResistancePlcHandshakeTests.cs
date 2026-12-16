using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistancePlcHandshakeTests
{
    [Fact]
    public async Task ReadAsync_MapsBitsAndWordAddresses()
    {
        FakeWordAccess plc = new();
        plc.Words[InternalResistanceAddressTable.Word(HardwareDeviceTypes.KeyenceMc, 300, 1)] = 0b11;
        plc.Words[InternalResistanceAddressTable.Word(HardwareDeviceTypes.KeyenceMc, 300, 10)] = 2;
        InternalResistancePlcHandshake handshake = new(plc, 300);

        InternalResistancePlcSnapshot snapshot = await handshake.ReadAsync(CancellationToken.None);

        Assert.True(snapshot.StartRequest);
        Assert.True(snapshot.ResetRequest);
        Assert.Equal(2, snapshot.AckWord);
        Assert.Equal(new[] { "DM301", "DM310" }, plc.ReadWords);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(2, true, false)]
    [InlineData(3, false, false)]
    [InlineData(4, false, false)]
    [InlineData(65535, false, false)]
    public async Task ReadAsync_AckIsExactWholeWord(ushort ack, bool busy, bool ready)
    {
        FakeWordAccess plc = new();
        plc.Words["DM310"] = ack;
        InternalResistancePlcSnapshot snapshot = await new InternalResistancePlcHandshake(plc, 300).ReadAsync();
        Assert.Equal(busy, snapshot.IsBusy);
        Assert.Equal(ready, snapshot.IsResultReady);
        Assert.Equal(ack is 0 or 1 or 2, snapshot.IsValidAck);
    }

    [Fact]
    public async Task ReadBarcode_RemovesEmbeddedControlsAndWhitespaceAndLimits24Characters()
    {
        FakeWordAccess plc = new();
        plc.Strings["DM320"] = " A\tB\nC\0DＥＦ ";
        InternalResistancePlcHandshake handshake = new(plc, 300);
        Assert.Equal("ABCDＥＦ", await handshake.ReadBarcodeAsync(24));
        Assert.Equal(24, plc.LastStringLength);
    }

    [Fact]
    public async Task ReadAsync_NoBits_ReturnsIdleSnapshot()
    {
        FakeWordAccess plc = new();
        InternalResistancePlcHandshake handshake = new(plc, 300);

        InternalResistancePlcSnapshot snapshot = await handshake.ReadAsync(CancellationToken.None);

        Assert.False(snapshot.StartRequest);
        Assert.False(snapshot.ResetRequest);
        Assert.Equal(0, snapshot.AckWord);
    }

    [Fact]
    public async Task WriteAckAndResult_UseWordLevelAddresses()
    {
        FakeWordAccess plc = new();
        InternalResistancePlcHandshake handshake = new(plc, 500);

        await handshake.WriteAckAsync(InternalResistanceAddressTable.AckResultReady, CancellationToken.None);
        await handshake.WriteResultAsync(InternalResistanceAddressTable.ResultNg, CancellationToken.None);

        Assert.Equal(1, plc.Words["DM510"]);
        Assert.Equal(2, plc.Words["DM513"]);
    }

    [Fact]
    public async Task ValidationFailBit_SetsBit0AndClearPreservesOtherBits()
    {
        FakeWordAccess plc = new();
        plc.Words["DM314"] = 0b0100;
        InternalResistancePlcHandshake handshake = new(plc, 300);

        await handshake.WriteValidationFailAsync(CancellationToken.None);
        Assert.Equal((ushort)0b0101, plc.Words["DM314"]);

        await handshake.ClearValidationFailAsync(CancellationToken.None);
        Assert.Equal((ushort)0b0100, plc.Words["DM314"]);
    }

    [Fact]
    public async Task ReadBarcode_TrimsTerminators_AndReturnsEmptyWhenUnset()
    {
        FakeWordAccess plc = new();
        plc.Strings["DM320"] = "SN123\u0000\u0000";
        InternalResistancePlcHandshake handshake = new(plc, 300);

        Assert.Equal("SN123", await handshake.ReadBarcodeAsync(InternalResistanceAddressTable.BarcodeCharCount, CancellationToken.None));
        Assert.Equal(InternalResistanceAddressTable.BarcodeCharCount, plc.LastStringLength);

        plc.Strings["DM320"] = "\0\0\0";

        Assert.Equal(string.Empty, await handshake.ReadBarcodeAsync(InternalResistanceAddressTable.BarcodeCharCount, CancellationToken.None));
    }

    [Fact]
    public void BarcodeBlock_FitsWithinPlcBlockWidth()
    {
        Assert.True(
            InternalResistanceAddressTable.BarcodeWordOffset + ((InternalResistanceAddressTable.BarcodeCharCount + 1) / 2)
                <= InternalResistanceSectionValidator.PlcBlockWords,
            "条码字块必须落在子站 PLC 块宽内，否则会与相邻子站地址重叠。");
    }

    [Fact]
    public void AddressTable_BuildsAllPointsFromAddressStart()
    {
        IReadOnlyList<InternalResistanceAddressEntry> points =
            InternalResistanceAddressTable.ForAddressStart(700, HardwareDeviceTypes.KeyenceMc);

        Assert.Equal("DM701", points.Single(p => p.Key == "StartRequest").Address);
        Assert.Equal("DM710", points.Single(p => p.Key == "AckWord").Address);
        Assert.Equal("DM713", points.Single(p => p.Key == "ResultWord").Address);
        Assert.Equal("DM720", points.Single(p => p.Key == "Barcode").Address);
    }

    [Theory]
    [InlineData(1, 300)]
    [InlineData(2, 500)]
    [InlineData(0, 300)]
    [InlineData(3, 300)]
    public void AddressTable_ForStation_ResolvesMappedBaseWithFirstEntryFallback(int stationNumber, int expectedStart)
    {
        IReadOnlyList<InternalResistanceAddressEntry> points =
            InternalResistanceAddressTable.ForStation(stationNumber, HardwareDeviceTypes.KeyenceMc);

        Assert.Equal($"DM{expectedStart + 1}", points.Single(p => p.Key == "StartRequest").Address);
        Assert.Equal($"DM{expectedStart + 10}", points.Single(p => p.Key == "AckWord").Address);
        Assert.Equal($"DM{expectedStart + 20}", points.Single(p => p.Key == "Barcode").Address);
    }

    [Fact]
    public void AddressTable_UsesPlainDecimalForModbus()
    {
        IReadOnlyList<InternalResistanceAddressEntry> points =
            InternalResistanceAddressTable.ForAddressStart(700, HardwareDeviceTypes.ModbusTcp);

        Assert.Equal("701", points.Single(p => p.Key == "StartRequest").Address);
        Assert.Equal("720", points.Single(p => p.Key == "Barcode").Address);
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
