// ============================================================================
//  文件：ModbusRtuPlcOptions.cs
//  说明：Modbus-RTU PLC（RS485 串口）通讯配置（基于 HslCommunication 实现）。
//        默认值与伺服压机老程序（PLCUtils.MonitorRegisters_1）保持一致：
//        115200 / 8 / 偶校验 / 1 停止位、站号 1、CDAB、SleepTime 20ms、
//        接收超时 5000ms、RTS 关闭。
// ============================================================================

using System.IO.Ports;
using HslCommunication.Core;

namespace AppFramework.Hardware.PLC.Modbus.Models;

/// <summary>
/// Modbus-RTU PLC 客户端配置（串口参数 + 站号 + 超时）。
/// </summary>
public sealed class ModbusRtuPlcOptions
{
    /// <summary>PLC 名称标识（注册到 PLC 管理器的唯一键）</summary>
    public string Name { get; set; } = "ModbusRtuPlc";

    /// <summary>串口名（如 COM1）</summary>
    public string PortName { get; set; } = "COM1";

    /// <summary>波特率（伺服压机现场固定 115200）</summary>
    public int BaudRate { get; set; } = 115200;

    /// <summary>数据位（7/8）</summary>
    public int DataBits { get; set; } = 8;

    /// <summary>校验位（伺服压机现场为偶校验）</summary>
    public Parity Parity { get; set; } = Parity.Even;

    /// <summary>停止位</summary>
    public StopBits StopBits { get; set; } = StopBits.One;

    /// <summary>站号/从站地址</summary>
    public byte Station { get; set; } = 1;

    /// <summary>连接超时(ms)：串口无握手，作为探活读的预算保留（不参与 HSL 建链）</summary>
    public int ConnectTimeoutMs { get; set; } = 1000;

    /// <summary>接收超时(ms)（老程序 PipeSerialPort.ReceiveTimeOut = 5000）</summary>
    public int ReceiveTimeoutMs { get; set; } = 5000;

    /// <summary>RTS 使能（老程序 false）</summary>
    public bool RtsEnable { get; set; }

    /// <summary>发送后静默延时(ms)（老程序 PipeSerialPort.SleepTime = 20）</summary>
    public int SleepTimeMs { get; set; } = 20;

    /// <summary>
    /// 心跳读地址（探活/连接验链路寄存器，代码默认与老程序读的首个保持寄存器
    /// "5376"（压机使能状态）逐字一致；声明为固定心跳读槽 HardwareLogicalAddress.HeartbeatRead）
    /// </summary>
    public string HeartbeatAddress { get; set; } = "5376";

    /// <summary>
    /// 心跳写地址（双向心跳设备的喂狗/下发寄存器；默认 null = 不启用写向）
    /// </summary>
    public string? HeartbeatWriteAddress { get; set; }

    /// <summary>字符串读写的固定长度（字符数）；条码等定长读取按请求长度覆盖本值。</summary>
    public ushort StringLength { get; set; } = 32;

    /// <summary>32 位数据字序（老程序固定 CDAB）。</summary>
    public DataFormat DataFormat { get; set; } = DataFormat.CDAB;

    /// <summary>字符串字节序反转（老程序固定 false）。</summary>
    public bool IsStringReverse { get; set; }

    /// <summary>
    /// 串口初始化参数串（HSL PipeSerialPort.SerialPortInni 接受的
    /// "端口-波特率-数据位-校验位-停止位" 形式，如 "COM1-115200-8-E-1"）。
    /// </summary>
    public string ToSerialPortInni() => BuildSerialPortInni(PortName, BaudRate, DataBits, Parity, StopBits);

    /// <summary>拼装 HSL 串口参数串（单点实现，测试与运行期共用）</summary>
    public static string BuildSerialPortInni(string portName, int baudRate, int dataBits, Parity parity, StopBits stopBits)
        => $"{portName}-{baudRate}-{dataBits}-{ToParityCode(parity)}-{ToStopBitsCode(stopBits)}";

    /// <summary>校验位 → HSL 参数串单字符码（None/Odd/Even/Mark/Space）</summary>
    public static string ToParityCode(Parity parity) => parity switch
    {
        Parity.None => "N",
        Parity.Odd => "O",
        Parity.Even => "E",
        Parity.Mark => "M",
        Parity.Space => "S",
        _ => "N"
    };

    /// <summary>停止位 → HSL 参数串文本码（1 / 1.5 / 2）</summary>
    public static string ToStopBitsCode(StopBits stopBits) => stopBits switch
    {
        StopBits.One => "1",
        StopBits.OnePointFive => "1.5",
        StopBits.Two => "2",
        _ => "1"
    };

    /// <summary>参数串文本 → 校验位（非法/缺省回退 Even）</summary>
    public static Parity ParseParity(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "N" or "NONE" => Parity.None,
        "O" or "ODD" => Parity.Odd,
        "E" or "EVEN" => Parity.Even,
        "M" or "MARK" => Parity.Mark,
        "S" or "SPACE" => Parity.Space,
        _ => Parity.Even
    };

    /// <summary>参数串文本 → 停止位（非法/缺省回退 One）</summary>
    public static StopBits ParseStopBits(string? text) => text?.Trim() switch
    {
        "1.5" or "OnePointFive" => StopBits.OnePointFive,
        "2" or "Two" => StopBits.Two,
        _ => StopBits.One
    };
}
