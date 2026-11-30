namespace AppFramework.Module.RightWiperMotor.Models;

public sealed class RightWiperStationSection
{
    public string AdbPath { get; set; } = string.Empty;

    public string AdbDeviceId { get; set; } = string.Empty;

    public int? AdbCommandTimeoutMs { get; set; }

    public int? AdbRateLimitMs { get; set; }

    public int PlcCommandTimeoutMs { get; set; } = 3000;

    public int PlcReadyTimeoutMs { get; set; } = 15000;
}
