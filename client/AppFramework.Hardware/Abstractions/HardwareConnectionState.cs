namespace AppFramework.Hardware.Abstractions;

/// <summary>
/// 硬件连接状态（所有硬件统一状态机）
/// </summary>
public enum HardwareConnectionState
{
    /// <summary>
    /// 未连接
    /// </summary>
    Disconnected,

    /// <summary>
    /// 正在连接
    /// </summary>
    Connecting,

    /// <summary>
    /// 已连接
    /// </summary>
    Connected,

    /// <summary>
    /// 连接/通讯错误
    /// </summary>
    Error
}
