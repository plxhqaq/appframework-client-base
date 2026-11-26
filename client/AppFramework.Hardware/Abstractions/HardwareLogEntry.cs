namespace AppFramework.Hardware.Abstractions;

/// <summary>
/// 硬件日志条目（内存缓冲条目，供设备主页展示）
/// </summary>
public sealed class HardwareLogEntry
{
    /// <summary>
    /// 记录时间
    /// </summary>
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

    /// <summary>
    /// 日志级别
    /// </summary>
    public HardwareLogLevel Level { get; init; } = HardwareLogLevel.Info;

    /// <summary>
    /// 日志消息
    /// </summary>
    public string Message { get; init; } = string.Empty;
}
