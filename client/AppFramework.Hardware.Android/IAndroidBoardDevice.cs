namespace AppFramework.Hardware.Android;

/// <summary>
/// Android 主板设备标记。只表达通用 ADB/主板能力，不包含任何厂商命令知识；
/// TR155 等薄适配器应通过 <see cref="IAndroidDevice.ExecuteAdbAsync"/> 下发自行拼装的完整载荷。
/// </summary>
public interface IAndroidBoardDevice : IAndroidDevice
{
    /// <summary>验证目标序列号仍处于 ADB 的 device 状态。</summary>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);
}
