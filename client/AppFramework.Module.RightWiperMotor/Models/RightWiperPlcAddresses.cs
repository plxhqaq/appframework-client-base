using AppFramework.Core.Internationalization;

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

    /// <summary>测高触发信号，复用原视觉拍照位。</summary>
    public string HeightTrigger { get; set; } = string.Empty;

    /// <summary>测高结果数值，复用原视觉角度结果地址位。</summary>
    public string HeightValue { get; set; } = string.Empty;

    /// <summary>测高完成反馈，复用原视觉反馈 OK 位。</summary>
    public string HeightReady { get; set; } = string.Empty;

    /// <summary>外部传感器检测方式下的转速地址；陪测核心板方式不使用。</summary>
    public string RotationalSpeed { get; set; } = string.Empty;

    public static RightWiperPlcAddresses CreateForStation(int stationNumber)
    {
        if (stationNumber is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stationNumber),
                LanguageManager.Instance["RW_Error_StationRange"]);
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
            HeightTrigger = (590 + offset).ToString(),
            HeightValue = (600 + offset * 2).ToString(),
            HeightReady = (620 + offset * 2).ToString(),
            RotationalSpeed = (210 + offset * 2).ToString(),
        };
    }
}
