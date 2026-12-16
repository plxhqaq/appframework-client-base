using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>TH2690 物理连接模式。LAN 当前仅按 Raw TCP + LF 候选实现接入。</summary>
public enum Th2690ConnectionMode
{
    Com,
    Lan
}

/// <summary>
/// TH2690 连接参数。串口固定 8 数据位、1 停止位、无校验、无握手，命令与响应以 LF 结束。
/// LAN 的承载方式、终止符与回包格式尚未实机确认，当前 Raw TCP + LF 仅为候选实现。
/// </summary>
public sealed class Th2690ConnectionOptions
{
    private static readonly HashSet<int> SupportedBaudRates = [9600, 38400, 57600, 115200];

    public Th2690ConnectionMode Mode { get; init; } = Th2690ConnectionMode.Com;

    public string PortName { get; init; } = "COM1";

    public int BaudRate { get; init; } = 9600;

    public string Host { get; init; } = string.Empty;

    public int Port { get; init; }

    public int CommandTimeoutMs { get; init; } = 2000;

    public int ResponseTimeoutMs { get; init; } = 5000;

    public int HandshakeTimeoutMs { get; init; } = 5000;

    public InstrumentCommandFormatOptions CommandFormat { get; init; } = new()
    {
        Delimiter = InstrumentCommandDelimiter.Lf
    };

    public TimeSpan CommandTimeout => TimeSpan.FromMilliseconds(CommandTimeoutMs);

    public TimeSpan ResponseTimeout => TimeSpan.FromMilliseconds(ResponseTimeoutMs);

    public TimeSpan HandshakeTimeout => TimeSpan.FromMilliseconds(HandshakeTimeoutMs);

    public void Validate()
    {
        CommandFormat.EnsureSupported();
        ValidateTimeout(CommandTimeoutMs, nameof(CommandTimeoutMs));
        ValidateTimeout(ResponseTimeoutMs, nameof(ResponseTimeoutMs));
        ValidateTimeout(HandshakeTimeoutMs, nameof(HandshakeTimeoutMs));

        switch (Mode)
        {
            case Th2690ConnectionMode.Com:
                ValidateComOptions();
                break;
            case Th2690ConnectionMode.Lan:
                ValidateLanOptions();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "Unsupported TH2690 connection mode.");
        }
    }

    public static Th2690ConnectionMode ParseMode(string? value)
    {
        string normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized switch
        {
            "com" => Th2690ConnectionMode.Com,
            "lan" => Th2690ConnectionMode.Lan,
            _ => throw new ArgumentException("TH2690 Mode must be Com or Lan.", nameof(value))
        };
    }

    private void ValidateComOptions()
    {
        if (string.IsNullOrWhiteSpace(PortName))
        {
            throw new ArgumentException("A COM port name is required.", nameof(PortName));
        }

        string normalized = PortName.Trim();
        if (!normalized.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(normalized[3..], out int portNumber)
            || portNumber <= 0)
        {
            throw new ArgumentException("COM port name must use the form COM1, COM2, ...", nameof(PortName));
        }

        if (!SupportedBaudRates.Contains(BaudRate))
        {
            throw new ArgumentOutOfRangeException(
                nameof(BaudRate),
                BaudRate,
                "TH2690 supports only 9600, 38400, 57600 and 115200 baud.");
        }
    }

    private void ValidateLanOptions()
    {
        if (!System.Net.IPAddress.TryParse(Host?.Trim(), out _))
        {
            throw new ArgumentException("LAN Host must be a valid IPv4 or IPv6 address.", nameof(Host));
        }

        if (Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), Port, "LAN port must be between 1 and 65535.");
        }
    }

    private static void ValidateTimeout(int value, string name)
    {
        if (value is < 100 or > 120000)
        {
            throw new ArgumentOutOfRangeException(name, value, "Timeout must be between 100 and 120000 ms.");
        }
    }
}
