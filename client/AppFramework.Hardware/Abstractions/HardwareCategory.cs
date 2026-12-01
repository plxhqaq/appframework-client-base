namespace AppFramework.Hardware.Abstractions;

/// <summary>
/// 硬件类别（设备主页分组与注册表键组成部分）
/// </summary>
public enum HardwareCategory
{
    /// <summary>
    /// 数据采集器
    /// </summary>
    Collector,

    /// <summary>
    /// PLC
    /// </summary>
    Plc,

    /// <summary>
    /// 伺服压机（含驱动总线；与 PLC 分列，拥有独立配置段与设置页）
    /// </summary>
    ServoPress,

    /// <summary>
    /// 扫码枪
    /// </summary>
    Scanner,

    /// <summary>
    /// 仪器类设备（测试仪器，如 TH9110 绝缘耐压测试仪）
    /// </summary>
    Instrument,

    /// <summary>
    /// 其他硬件（控制卡等）
    /// </summary>
    Other,

    /// <summary>ADB 安卓设备</summary>
    AndroidDevice
}
