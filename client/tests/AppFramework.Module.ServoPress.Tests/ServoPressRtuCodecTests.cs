// ============================================================================
//  文件：ServoPressRtuCodecTests.cs
//  说明：专用 Modbus-RTU 帧编解码/CRC/32 位CDAB（低字在前）/连接选项/插件接口类型断言。
// ============================================================================

using System.IO.Ports;
using AppFramework.Hardware.PLC.Modbus;
using AppFramework.Hardware.PLC.Modbus.Plugins;
using AppFramework.Hardware.PLC.ServoPress;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressRtuCodecTests
{
    [Fact]
    public void ReadHoldingFrame_HasCorrectBytesAndCrc()
    {
        byte[] frame = ServoPressRtuCodec.BuildReadHolding(1, 5376, 20);
        Assert.Equal(8, frame.Length);
        Assert.Equal(1, frame[0]);
        Assert.Equal(0x03, frame[1]);
        Assert.Equal(0x15, frame[2]); // 5376 = 0x1500
        Assert.Equal(0x00, frame[3]);
        Assert.Equal(0x00, frame[4]);
        Assert.Equal(0x14, frame[5]);
        Assert.True(ServoPressRtuCodec.ValidateCrc(frame));
        frame[3] ^= 0x01;
        Assert.False(ServoPressRtuCodec.ValidateCrc(frame));
    }

    [Fact]
    public void WriteSingleAndMultipleFrames_HaveCorrectShape()
    {
        byte[] single = ServoPressRtuCodec.BuildWriteSingle(1, 0x2000, 1);
        Assert.Equal(8, single.Length);
        Assert.Equal(0x06, single[1]);
        Assert.Equal(0x20, single[2]);
        Assert.Equal(0x00, single[3]);
        Assert.True(ServoPressRtuCodec.ValidateCrc(single));

        byte[] multi = ServoPressRtuCodec.BuildWriteMultiple(1, 0x2000, [1, 2, 0x1234]);
        Assert.Equal(9 + 6, multi.Length);
        Assert.Equal(0x10, multi[1]);
        Assert.Equal(3, (multi[4] << 8) | multi[5]);
        Assert.Equal(6, multi[6]);
        Assert.Equal(0x12, multi[11]);
        Assert.Equal(0x34, multi[12]);
        Assert.True(ServoPressRtuCodec.ValidateCrc(multi));
    }

    [Fact]
    public void Crc16_MatchesKnownModbusVector()
    {
        // 标准向量：01 03 00 00 00 01 -> CRC 0x0A84（低字节在前 84 0A）
        ushort crc = ServoPressRtuCodec.Crc16([0x01, 0x03, 0x00, 0x00, 0x00, 0x01]);
        Assert.Equal(0x0A84, crc);
    }

    [Fact]
    public void Int32WordOrder_LowWordFirst_CDAB()
    {
        // 表口径：低16位在低地址、高16位在高地址
        Assert.Equal(0x12345678, ServoPressRtuCodec.CombineInt32(0x5678, 0x1234, signed: false));
        Assert.Equal(-150, ServoPressRtuCodec.CombineInt32(unchecked((ushort)(short)-150), 0xFFFF, signed: true));
        (ushort low, ushort high) = ServoPressRtuCodec.Split32(-150);
        Assert.Equal(unchecked((ushort)(short)-150), low);
        Assert.Equal(0xFFFF, high);
        (ushort low2, ushort high2) = ServoPressRtuCodec.Split32(0x12345678);
        Assert.Equal(0x5678, low2);
        Assert.Equal(0x1234, high2);
    }

    [Fact]
    public void FloatAndDoubleWordOrder_RoundTripLowWordFirst()
    {
        foreach (float value in new[] { 0f, 1.5f, -150.25f, 9.80665f, float.MinValue })
        {
            (ushort low, ushort high) = ServoPressRtuCodec.SplitFloat(value);
            Assert.Equal(value, ServoPressRtuCodec.CombineFloat(low, high));
        }

        // IEEE754 单精度位模式锚定字序：1.0f = 0x3F800000 → 低字 0x0000、高字 0x3F80
        (ushort low1, ushort high1) = ServoPressRtuCodec.SplitFloat(1.0f);
        Assert.Equal((ushort)0x0000, low1);
        Assert.Equal((ushort)0x3F80, high1);

        foreach (double value in new[] { 0d, 1.5d, -150.25d, 9.80665d, double.MinValue })
        {
            ushort[] regs = ServoPressRtuCodec.SplitDouble(value);
            Assert.Equal(4, regs.Length);
            Assert.Equal(value, ServoPressRtuCodec.CombineDouble(regs));
        }
    }

    [Fact]
    public void Options_DefaultRs485EvenParity115200_AndParseSettings()
    {
        XinjeHpfServoPressOptions defaults = XinjeHpfServoPressOptions.FromSettings("Press1", null);
        Assert.Equal("Press1", defaults.Name);
        Assert.Equal("COM1", defaults.PortName);
        Assert.Equal(115200, defaults.BaudRate);
        Assert.Equal(8, defaults.DataBits);
        Assert.Equal(Parity.Even, defaults.Parity);
        Assert.Equal(StopBits.One, defaults.StopBits);
        Assert.Equal(1, defaults.Station);
        Assert.Equal(300, defaults.ResponseTimeoutMs);
        Assert.Equal(2, defaults.RetryCount);
        Assert.Equal("RS485", defaults.InterfaceType);
        Assert.False(defaults.SecondaryPortEnabled);
        Assert.Equal("RS232", defaults.SecondaryInterfaceType);
        Assert.Equal("COM2", defaults.SecondaryPortName);

        XinjeHpfServoPressOptions parsed = XinjeHpfServoPressOptions.FromSettings("P2", new Dictionary<string, string>
        {
            ["PortName"] = "COM7",
            ["BaudRate"] = "57600",
            ["Parity"] = "None",
            ["Station"] = "3",
            ["ReceiveTimeoutMs"] = "500",
            ["RetryCount"] = "4",
            ["InterfaceType"] = "rs232",
            ["SecondaryPortEnabled"] = "true",
            ["SecondaryInterfaceType"] = "rs485",
            ["SecondaryPortName"] = " COM5 "
        });
        Assert.Equal("COM7", parsed.PortName);
        Assert.Equal(57600, parsed.BaudRate);
        Assert.Equal(Parity.None, parsed.Parity);
        Assert.Equal(3, parsed.Station);
        Assert.Equal(500, parsed.ResponseTimeoutMs);
        Assert.Equal(4, parsed.RetryCount);
        Assert.Equal("RS232", parsed.InterfaceType);
        Assert.True(parsed.SecondaryPortEnabled);
        Assert.Equal("RS485", parsed.SecondaryInterfaceType);
        Assert.Equal("COM5", parsed.SecondaryPortName);
    }

    [Fact]
    public void Plugin_DeclaresInterfaceTypeDefaultRs485AndRetryCount()
    {
        IReadOnlyList<AppFramework.Hardware.Abstractions.ConnectionPropertyDescriptor> props =
            XinjeHpfServoPressPlugin.Instance.ConnectionProperties;
        AppFramework.Hardware.Abstractions.ConnectionPropertyDescriptor iface = props.Single(p => p.Key == "InterfaceType");
        Assert.Equal("RS485", iface.DefaultValue);
        Assert.Contains(props, p => p.Key == "RetryCount");
        Assert.Contains(props, p => p.Key == "PortName" && p.DefaultValue == "COM1");

        // 需求3：副串口设置紧跟在主「接口类型」之后，且依赖副串口开关显隐
        int ifaceIndex = props.ToList().FindIndex(p => p.Key == "InterfaceType");
        int enabledIndex = props.ToList().FindIndex(p => p.Key == "SecondaryPortEnabled");
        int secondaryIfaceIndex = props.ToList().FindIndex(p => p.Key == "SecondaryInterfaceType");
        int secondaryPortIndex = props.ToList().FindIndex(p => p.Key == "SecondaryPortName");
        Assert.True(ifaceIndex >= 0 && enabledIndex == ifaceIndex + 1);
        Assert.Equal(enabledIndex + 1, secondaryIfaceIndex);
        Assert.Equal(secondaryIfaceIndex + 1, secondaryPortIndex);

        AppFramework.Hardware.Abstractions.ConnectionPropertyDescriptor secondaryEnabled = props.Single(p => p.Key == "SecondaryPortEnabled");
        Assert.Equal("false", secondaryEnabled.DefaultValue);
        Assert.Equal(AppFramework.Hardware.Abstractions.PropertyEditorKind.Choice, secondaryEnabled.Kind);
        AppFramework.Hardware.Abstractions.ConnectionPropertyDescriptor secondaryIface = props.Single(p => p.Key == "SecondaryInterfaceType");
        Assert.Equal("RS232", secondaryIface.DefaultValue);
        Assert.Equal("SecondaryPortEnabled", secondaryIface.VisibleWhenKey);
        Assert.NotNull(secondaryIface.VisibleWhenValues);
        Assert.Contains("true", secondaryIface.VisibleWhenValues!);
        AppFramework.Hardware.Abstractions.ConnectionPropertyDescriptor secondaryPort = props.Single(p => p.Key == "SecondaryPortName");
        Assert.Equal("COM2", secondaryPort.DefaultValue);
        Assert.Equal("SecondaryPortEnabled", secondaryPort.VisibleWhenKey);
    }
}
