using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.PLC.Keyence;
using AppFramework.Hardware.PLC.Keyence.Models;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class KeyenceMcPlcOptionsTests
{
    [Fact]
    public void HardwareDeviceTypes_ExposesKeyenceMcAndTh2518A30()
    {
        Assert.Equal("KeyenceMc", HardwareDeviceTypes.KeyenceMc);
        Assert.Equal("TH2518A30", HardwareDeviceTypes.TH2518A30);
    }

    [Fact]
    public void ReadStringWordOrder_RestoresHighByteFirstChars()
    {
        Assert.Equal("123456", KeyenceMcPlcClient.FixStringWordOrder("214365"));
        Assert.Equal("12345", KeyenceMcPlcClient.FixStringWordOrder("21435"));
        Assert.Equal("A", KeyenceMcPlcClient.FixStringWordOrder("A"));
        Assert.Equal(string.Empty, KeyenceMcPlcClient.FixStringWordOrder(string.Empty));
    }

    [Fact]
    public void Options_HaveSafeDefaults()
    {
        KeyenceMcPlcOptions options = new() { Name = "K1" };
        Assert.Equal("192.168.0.10", options.IpAddress);
        Assert.Equal(5000, options.Port);
        Assert.Equal("DM3000", options.HeartbeatAddress);
        Assert.Equal("DM3002", options.HeartbeatWriteAddress);
        Assert.Equal(1000, options.ConnectTimeoutMs);
    }
}
