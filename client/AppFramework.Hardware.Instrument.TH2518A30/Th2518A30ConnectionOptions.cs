namespace AppFramework.Hardware.Instrument.TH2518A30;

public sealed class Th2518A30ConnectionOptions
{
    public string IpAddress { get; set; } = "192.168.1.210";
    public int TcpPort { get; set; } = 8000;
    public int ConnectTimeoutMs { get; set; } = 3000;
    public int ResponseTimeoutMs { get; set; } = 30000;
}
