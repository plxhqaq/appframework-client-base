namespace AppFramework.Module.RightWiperMotor.Models;

public sealed class RightWiperStationSection
{
    public int PlcCommandTimeoutMs { get; set; } = 3000;

    public int PlcReadyTimeoutMs { get; set; } = 15000;
}
