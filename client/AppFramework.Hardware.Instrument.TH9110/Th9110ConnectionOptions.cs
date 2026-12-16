// ============================================================================
//  文件：Th9110ConnectionOptions.cs
//  说明：TH9110 连接参数（由 Th9110Plugin 按插件描述符声明从 InstrumentInstanceConfig
//        解析后注入设备/传输层）。双传输模式：
//        - Com：本机 RS232 串口（数据位/停止位/校验位/流控可配，结束符 NL，
//          字符回显软件联络）；
//        - Tcp：串口转网口透传（卓岚 ZLAN5103K 等）——串口侧参数在转换器上配置，
//          本端仅需 IP/端口，协议行为与串口直连完全一致。
// ============================================================================

using System.IO.Ports;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH9110;

/// <summary>仪器传输模式</summary>
public enum Th9110TransportMode
{
    /// <summary>本机 RS232 串口直连</summary>
    Com,

    /// <summary>串口转网口透传（TCP 客户端连接 ZLAN 等转换器的 TCP 服务端）</summary>
    Tcp
}

/// <summary>TH9110 连接参数（不可变）</summary>
public sealed class Th9110ConnectionOptions
{
    /// <summary>传输模式（Com / Tcp）</summary>
    public required Th9110TransportMode Mode { get; init; }

    /// <summary>串口名（Mode=Com 有效，如 COM3）</summary>
    public string PortName { get; init; } = "COM1";

    /// <summary>波特率（9600/19200/38400/115200；仪表侧须一致）</summary>
    public int BaudRate { get; init; } = 9600;

    /// <summary>数据位（5-8；仪表侧须一致；缺省 8）</summary>
    public int DataBits { get; init; } = 8;

    /// <summary>停止位（One/OnePointFive/Two；仪表侧须一致；缺省 One）</summary>
    public StopBits StopBits { get; init; } = StopBits.One;

    /// <summary>校验位（None/Odd/Even/Mark/Space；仪表侧须一致；缺省 None）</summary>
    public Parity Parity { get; init; } = Parity.None;

    /// <summary>流控握手（None/XOnXOff/RequestToSend/RequestToSendXOnXOff；缺省 None）</summary>
    public Handshake Handshake { get; init; } = Handshake.None;

    /// <summary>转换器 IP（Mode=Tcp 有效）</summary>
    public string IpAddress { get; init; } = "192.168.1.200";

    /// <summary>转换器 TCP 端口（Mode=Tcp 有效；按现场 ZLAN 配置填写）</summary>
    public int TcpPort { get; init; } = 23;

    /// <summary>连接握手时非总线触发模式是否自动下发切换为总线（BUS）</summary>
    public bool AutoSetBusTrigger { get; init; } = true;

    /// <summary>指令集/结束符/大小写配置（默认 SCPI + LF + 混合大小写）</summary>
    public InstrumentCommandFormatOptions CommandFormat { get; init; } = new()
    {
        Delimiter = InstrumentCommandDelimiter.Lf
    };

    /// <summary>校验当前配置（MODBUS 指令集未实现时拒绝）</summary>
    public void Validate() => CommandFormat.EnsureSupported();

    /// <summary>单条命令响应超时（默认 5s；握手/心跳引用各自的更短超时）</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>TCP 建连超时（默认 5s）</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>解析传输模式文本（非法回退 Com）</summary>
    /// <param name="value">配置文本（Com/Tcp，大小写不敏感）</param>
    public static Th9110TransportMode ParseMode(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "tcp" or "net" or "ethernet" => Th9110TransportMode.Tcp,
            _ => Th9110TransportMode.Com
        };

    /// <summary>解析数据位文本（5-8；非法回退 8）</summary>
    /// <param name="value">配置文本（数字）</param>
    public static int ParseDataBits(string value) =>
        int.TryParse(value.Trim(), out int bits) && bits is >= 5 and <= 8 ? bits : 8;

    /// <summary>解析停止位文本（兼容 1/One/1.5/OnePointFive/2/Two；非法回退 One）</summary>
    /// <param name="value">配置文本</param>
    public static StopBits ParseStopBits(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "1" or "one" => StopBits.One,
            "1.5" or "onepointfive" => StopBits.OnePointFive,
            "2" or "two" => StopBits.Two,
            _ => StopBits.One
        };

    /// <summary>解析校验位文本（None/Odd/Even/Mark/Space；非法回退 None）</summary>
    /// <param name="value">配置文本</param>
    public static Parity ParseParity(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "odd" => Parity.Odd,
            "even" => Parity.Even,
            "mark" => Parity.Mark,
            "space" => Parity.Space,
            _ => Parity.None
        };

    /// <summary>解析流控文本（None/XOnXOff/RequestToSend/RequestToSendXOnXOff，
    /// 兼容 XON/XOFF、RTS/CTS 常用写法；非法回退 None）</summary>
    /// <param name="value">配置文本</param>
    public static Handshake ParseHandshake(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "xonxoff" or "xon/xoff" => Handshake.XOnXOff,
            "requesttosend" or "rts" or "rtscts" or "rts/cts" => Handshake.RequestToSend,
            "requesttosendxonxoff" or "rtsctsxonxoff" or "rts/cts+xon/xoff" => Handshake.RequestToSendXOnXOff,
            _ => Handshake.None
        };
}
