using System.IO.Ports;

namespace AppFramework.Hardware.Instrument.Keithley2602;

/// <summary>Keithley 2602 RS-232 TSP 连接参数。命令与响应均以 CRLF 结束。</summary>
public sealed class Keithley2602ConnectionOptions
{
    public string PortName { get; init; } = "COM1";
    public int BaudRate { get; init; } = 9600;
    public int DataBits { get; init; } = 8;
    public StopBits StopBits { get; init; } = StopBits.One;
    public Parity Parity { get; init; } = Parity.None;
    public Handshake Handshake { get; init; } = Handshake.None;
    public int CommandTimeoutMs { get; init; } = 2000;
    public int ResponseTimeoutMs { get; init; } = 5000;
    public int HandshakeTimeoutMs { get; init; } = 5000;

    public TimeSpan CommandTimeout => TimeSpan.FromMilliseconds(CommandTimeoutMs);
    public TimeSpan ResponseTimeout => TimeSpan.FromMilliseconds(ResponseTimeoutMs);
    public TimeSpan HandshakeTimeout => TimeSpan.FromMilliseconds(HandshakeTimeoutMs);

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(PortName);
        if (BaudRate <= 0) throw new ArgumentOutOfRangeException(nameof(BaudRate));
        if (DataBits is < 5 or > 8) throw new ArgumentOutOfRangeException(nameof(DataBits));
        ValidateTimeout(CommandTimeoutMs, nameof(CommandTimeoutMs));
        ValidateTimeout(ResponseTimeoutMs, nameof(ResponseTimeoutMs));
        ValidateTimeout(HandshakeTimeoutMs, nameof(HandshakeTimeoutMs));
    }

    public static StopBits ParseStopBits(string value) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "one" => StopBits.One,
        "1.5" or "onepointfive" => StopBits.OnePointFive,
        "2" or "two" => StopBits.Two,
        _ => StopBits.One
    };

    public static Parity ParseParity(string value) => value.Trim().ToLowerInvariant() switch
    {
        "odd" => Parity.Odd,
        "even" => Parity.Even,
        "mark" => Parity.Mark,
        "space" => Parity.Space,
        _ => Parity.None
    };

    public static Handshake ParseHandshake(string value) => value.Trim().ToLowerInvariant() switch
    {
        "xonxoff" or "xon/xoff" => Handshake.XOnXOff,
        "requesttosend" or "rts" or "rtscts" or "rts/cts" => Handshake.RequestToSend,
        "requesttosendxonxoff" or "rtsctsxonxoff" or "rts/cts+xon/xoff" => Handshake.RequestToSendXOnXOff,
        _ => Handshake.None
    };

    private static void ValidateTimeout(int value, string name)
    {
        if (value is < 100 or > 120000) throw new ArgumentOutOfRangeException(name, value, "Timeout must be between 100 and 120000 ms.");
    }
}
