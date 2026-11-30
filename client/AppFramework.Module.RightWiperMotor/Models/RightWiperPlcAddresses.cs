namespace AppFramework.Module.RightWiperMotor.Models;

public sealed class RightWiperPlcAddresses
{
    public string Start { get; set; } = string.Empty;
    public string CylinderControl { get; set; } = string.Empty;
    public string CylinderReady { get; set; } = string.Empty;
    public string LoadControl { get; set; } = string.Empty;
    public string LoadReady { get; set; } = string.Empty;
    public string PhotoControl { get; set; } = string.Empty;
    public string PhotoReady { get; set; } = string.Empty;
    public string Alarm { get; set; } = string.Empty;
    public string CameraTrigger { get; set; } = string.Empty;
    public string ZeroAngle { get; set; } = string.Empty;
    public string CameraReady { get; set; } = string.Empty;
    public string RotationDirection { get; set; } = string.Empty;
    public string RotationalSpeed { get; set; } = string.Empty;

    public static RightWiperPlcAddresses CreateForStation(int stationNumber)
    {
        if (stationNumber is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(stationNumber), "右边刷测试仅支持 1–4 工位");
        }

        int offset = stationNumber - 1;
        return new RightWiperPlcAddresses
        {
            Start = (500 + offset).ToString(),
            CylinderControl = (510 + offset).ToString(),
            CylinderReady = (520 + offset).ToString(),
            LoadControl = (530 + offset).ToString(),
            LoadReady = (540 + offset).ToString(),
            PhotoControl = (550 + offset).ToString(),
            PhotoReady = (560 + offset).ToString(),
            Alarm = (570 + offset).ToString(),
            CameraTrigger = (590 + offset).ToString(),
            ZeroAngle = (600 + offset * 2).ToString(),
            CameraReady = (620 + offset * 2).ToString(),
            RotationDirection = (200 + offset).ToString(),
            RotationalSpeed = (210 + offset * 2).ToString(),
        };
    }
}
