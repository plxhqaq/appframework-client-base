namespace AppFramework.Hardware.Abstractions;

/// <summary>
/// 硬件配置项（只读展示用键值对，设备主页配置参数区数据源）
/// </summary>
public sealed class HardwareConfigItem
{
    /// <summary>
    /// 显示标签（已本地化的字符串）
    /// </summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>
    /// 显示值
    /// </summary>
    public string Value { get; init; } = string.Empty;
}
