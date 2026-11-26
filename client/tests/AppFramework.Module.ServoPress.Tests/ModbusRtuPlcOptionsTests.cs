// ============================================================================
//  文件：ModbusRtuPlcOptionsTests.cs
//  说明：Modbus-RTU 串口参数串拼装断言（实施计划 §8.1，口径对齐老程序
//        CommonDisplacementForceTest.PLCUtils：「COM1-115200-8-E-1」）。
//        该参数串直接交给 HSL PipeSerialPort.SerialPortInni：拼错一位（校验位
//        码、停止位码）在运行期表现为乱码/超时，现场极难定位，故在单测层锁死。
// ============================================================================

using System.IO.Ports;
using AppFramework.Hardware.PLC.Modbus.Models;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary><see cref="ModbusRtuPlcOptions"/> 的串口参数串与默认值断言。</summary>
public sealed class ModbusRtuPlcOptionsTests
{
    [Fact]
    public void Defaults_MatchServoPressFieldSettings()
    {
        ModbusRtuPlcOptions options = new();

        Assert.Equal("COM1", options.PortName);
        Assert.Equal(115200, options.BaudRate);
        Assert.Equal(8, options.DataBits);
        Assert.Equal(Parity.Even, options.Parity);
        Assert.Equal(StopBits.One, options.StopBits);
        Assert.Equal(1, options.Station);
        Assert.Equal(1000, options.ConnectTimeoutMs);
        Assert.Equal(5000, options.ReceiveTimeoutMs);
        Assert.False(options.RtsEnable);
        Assert.Equal(20, options.SleepTimeMs);
        Assert.Equal("5376", options.HeartbeatAddress);
        Assert.Null(options.HeartbeatWriteAddress);
    }

    [Fact]
    public void ToSerialPortInni_ProducesOldProgramFormat()
    {
        // 老程序 PLCUtils.MonitorRegisters_1 的串口初始化串，逐字一致
        Assert.Equal("COM1-115200-8-E-1", new ModbusRtuPlcOptions().ToSerialPortInni());
    }

    [Theory]
    [InlineData("COM3", 9600, 7, Parity.None, StopBits.Two, "COM3-9600-7-N-2")]
    [InlineData("COM12", 19200, 8, Parity.Odd, StopBits.One, "COM12-19200-8-O-1")]
    [InlineData("COM4", 38400, 8, Parity.Even, StopBits.OnePointFive, "COM4-38400-8-E-1.5")]
    [InlineData("COM9", 57600, 8, Parity.Mark, StopBits.One, "COM9-57600-8-M-1")]
    [InlineData("COM2", 115200, 8, Parity.Space, StopBits.One, "COM2-115200-8-S-1")]
    public void BuildSerialPortInni_MapsEveryField(
        string portName,
        int baudRate,
        int dataBits,
        Parity parity,
        StopBits stopBits,
        string expected)
    {
        Assert.Equal(expected, ModbusRtuPlcOptions.BuildSerialPortInni(portName, baudRate, dataBits, parity, stopBits));
    }

    [Theory]
    [InlineData(Parity.None, "N")]
    [InlineData(Parity.Odd, "O")]
    [InlineData(Parity.Even, "E")]
    [InlineData(Parity.Mark, "M")]
    [InlineData(Parity.Space, "S")]
    public void ToParityCode_MapsToHslSingleCharacter(Parity parity, string expected)
    {
        Assert.Equal(expected, ModbusRtuPlcOptions.ToParityCode(parity));
    }

    [Theory]
    [InlineData(StopBits.One, "1")]
    [InlineData(StopBits.OnePointFive, "1.5")]
    [InlineData(StopBits.Two, "2")]
    public void ToStopBitsCode_MapsToHslText(StopBits stopBits, string expected)
    {
        Assert.Equal(expected, ModbusRtuPlcOptions.ToStopBitsCode(stopBits));
    }

    [Theory]
    [InlineData(Parity.None)]
    [InlineData(Parity.Odd)]
    [InlineData(Parity.Even)]
    [InlineData(Parity.Mark)]
    [InlineData(Parity.Space)]
    public void ParityCode_RoundTrips(Parity parity)
    {
        Assert.Equal(parity, ModbusRtuPlcOptions.ParseParity(ModbusRtuPlcOptions.ToParityCode(parity)));
    }

    [Theory]
    [InlineData(StopBits.One)]
    [InlineData(StopBits.OnePointFive)]
    [InlineData(StopBits.Two)]
    public void StopBitsCode_RoundTrips(StopBits stopBits)
    {
        Assert.Equal(stopBits, ModbusRtuPlcOptions.ParseStopBits(ModbusRtuPlcOptions.ToStopBitsCode(stopBits)));
    }

    [Theory]
    [InlineData(null, Parity.Even)]      // 缺省（配置项未落）回退偶校验，与现场一致
    [InlineData("", Parity.Even)]
    [InlineData("garbage", Parity.Even)]
    [InlineData("e", Parity.Even)]
    [InlineData("EVEN", Parity.Even)]
    [InlineData("n", Parity.None)]
    [InlineData("ODD", Parity.Odd)]
    [InlineData(" M ", Parity.Mark)]
    [InlineData("S", Parity.Space)]
    public void ParseParity_IsCaseInsensitiveWithEvenFallback(string? text, Parity expected)
    {
        Assert.Equal(expected, ModbusRtuPlcOptions.ParseParity(text));
    }

    [Theory]
    [InlineData(null, StopBits.One)]
    [InlineData("", StopBits.One)]
    [InlineData("garbage", StopBits.One)]
    [InlineData("1", StopBits.One)]
    [InlineData("1.5", StopBits.OnePointFive)]
    [InlineData("OnePointFive", StopBits.OnePointFive)]
    [InlineData("2", StopBits.Two)]
    [InlineData("Two", StopBits.Two)]
    public void ParseStopBits_MapsKnownTextWithOneFallback(string? text, StopBits expected)
    {
        Assert.Equal(expected, ModbusRtuPlcOptions.ParseStopBits(text));
    }

    [Fact]
    public void SerialPortInni_ReflectsConfiguredOptions()
    {
        ModbusRtuPlcOptions options = new()
        {
            PortName = "COM6",
            BaudRate = 57600,
            DataBits = 7,
            Parity = Parity.Odd,
            StopBits = StopBits.Two,
        };

        Assert.Equal("COM6-57600-7-O-2", options.ToSerialPortInni());
    }
}
