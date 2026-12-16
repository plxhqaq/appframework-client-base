using System.IO.Ports;
using System.Net;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2518A30;

/// <summary>TH2518A-30 连接模式：串口或 LAN（Raw TCP）。</summary>
public enum Th2518A30ConnectionMode
{
    Com,
    Lan
}

public sealed class Th2518A30ConnectionOptions
{
    private static readonly HashSet<int> SupportedBaudRates = [9600, 19200, 38400, 57600, 115200];

    public Th2518A30ConnectionMode Mode { get; set; } = Th2518A30ConnectionMode.Lan;
    public string PortName { get; set; } = "COM1";
    public int BaudRate { get; set; } = 9600;
    public int DataBits { get; set; } = 8;
    public StopBits StopBits { get; set; } = StopBits.One;
    public Parity Parity { get; set; } = Parity.None;
    public string IpAddress { get; set; } = "192.168.1.210";
    public int TcpPort { get; set; } = 8000;
    public int ConnectTimeoutMs { get; set; } = 3000;
    public int ResponseTimeoutMs { get; set; } = 30000;
    public InstrumentCommandFormatOptions CommandFormat { get; set; } = new()
    {
        Delimiter = InstrumentCommandDelimiter.Lf
    };

    public static Th2518A30ConnectionMode ParseMode(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            "com" or "serial" => Th2518A30ConnectionMode.Com,
            _ => Th2518A30ConnectionMode.Lan
        };

    public static StopBits ParseStopBits(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "1.5" or "onepointfive" => StopBits.OnePointFive,
        "2" or "two" => StopBits.Two,
        _ => StopBits.One
    };

    public static Parity ParseParity(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "odd" => Parity.Odd,
        "even" => Parity.Even,
        "mark" => Parity.Mark,
        "space" => Parity.Space,
        _ => Parity.None
    };

    public void Validate()
    {
        CommandFormat.EnsureSupported();
        if (ConnectTimeoutMs is < 100 or > 60000)
        {
            throw new ArgumentOutOfRangeException(nameof(ConnectTimeoutMs), ConnectTimeoutMs, "连接超时必须在 100–60000ms 之间。");
        }
        if (ResponseTimeoutMs is < 100 or > 120000)
        {
            throw new ArgumentOutOfRangeException(nameof(ResponseTimeoutMs), ResponseTimeoutMs, "响应超时必须在 100–120000ms 之间。");
        }
        switch (Mode)
        {
            case Th2518A30ConnectionMode.Com:
                if (string.IsNullOrWhiteSpace(PortName))
                {
                    throw new ArgumentException("必须指定串口名称。", nameof(PortName));
                }
                string normalized = PortName.Trim();
                if (!normalized.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                    || !int.TryParse(normalized[3..], out int portNumber)
                    || portNumber <= 0)
                {
                    throw new ArgumentException("串口名称必须形如 COM1、COM2……", nameof(PortName));
                }
                if (!SupportedBaudRates.Contains(BaudRate))
                {
                    throw new ArgumentOutOfRangeException(nameof(BaudRate), BaudRate, "TH2518A-30 仅支持 9600/19200/38400/57600/115200 波特率。");
                }
                if (DataBits is < 5 or > 8)
                {
                    throw new ArgumentOutOfRangeException(nameof(DataBits), DataBits, "数据位必须为 5–8。");
                }
                break;
            case Th2518A30ConnectionMode.Lan:
                if (!IPAddress.TryParse(IpAddress?.Trim(), out _))
                {
                    throw new ArgumentException("LAN IP 地址无效。", nameof(IpAddress));
                }
                if (TcpPort is < 1 or > 65535)
                {
                    throw new ArgumentOutOfRangeException(nameof(TcpPort), TcpPort, "TCP 端口必须在 1–65535 之间。");
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "不支持的 TH2518A-30 连接模式。");
        }
    }
}
