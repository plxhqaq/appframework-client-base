using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class PlcAddressFormatTests
{
    [Fact]
    public void Word_KeyenceMc_UsesDmPrefix()
    {
        Assert.Equal("DM321", PlcAddressFormat.Word(HardwareDeviceTypes.KeyenceMc, 320, 1));
    }

    [Theory]
    [InlineData(HardwareDeviceTypes.ModbusTcp)]
    [InlineData(HardwareDeviceTypes.ModbusRtu)]
    [InlineData(null)]
    [InlineData("UnknownPlc")]
    public void Word_NonKeyence_UsesPlainDecimal(string? typeId)
    {
        Assert.Equal("321", PlcAddressFormat.Word(typeId, 320, 1));
    }

    [Fact]
    public void IsKeyence_IsCaseInsensitive()
    {
        Assert.True(PlcAddressFormat.IsKeyence(HardwareDeviceTypes.KeyenceMc.ToUpperInvariant()));
        Assert.False(PlcAddressFormat.IsKeyence(HardwareDeviceTypes.ModbusTcp));
        Assert.False(PlcAddressFormat.IsKeyence(null));
    }

    [Fact]
    public void WordBit_UsesBrandSpecificWordWithDotBit()
    {
        Assert.Equal("DM301.0", PlcAddressFormat.WordBit(HardwareDeviceTypes.KeyenceMc, 301, 0));
        Assert.Equal("DM313.1", PlcAddressFormat.WordBit(HardwareDeviceTypes.KeyenceMc, 313, 1));
        Assert.Equal("301.0", PlcAddressFormat.WordBit(HardwareDeviceTypes.ModbusTcp, 301, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlcAddressFormat.WordBit(HardwareDeviceTypes.KeyenceMc, 301, 16));
    }

    [Theory]
    [InlineData("301.0", true, "301", 0)]
    [InlineData("313.15", true, "313", 15)]
    [InlineData("DM301.0", false, null, 0)]
    [InlineData("301.16", false, null, 0)]
    [InlineData("301", false, null, 0)]
    [InlineData("301.0.1", false, null, 0)]
    [InlineData("", false, null, 0)]
    public void TryParseWordBit_OnlyMatchesModbusDigitWordDotBit(string address, bool expected,
        string? wordAddress, int bit)
    {
        Assert.Equal(expected, PlcAddressFormat.TryParseWordBit(address, out string parsedWord, out int parsedBit));
        if (expected)
        {
            Assert.Equal(wordAddress, parsedWord);
            Assert.Equal(bit, parsedBit);
        }
    }
}
