using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.InsulationResistance.Tests;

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
}
