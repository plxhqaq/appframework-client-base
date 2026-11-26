namespace AppFramework.Hardware.Manager;

/// <summary>
/// 统一硬件注册表接口。
/// 持有当前运行时全部硬件设备实例（键为 类别:名称），
/// 是设备主页与状态栏指示灯的唯一数据源。
/// 线程安全。
/// </summary>
public interface IHardwareRegistry
{
    /// <summary>
    /// 所有已注册设备（只读快照）
    /// </summary>
    IReadOnlyList<Abstractions.IHardwareDevice> Devices { get; }

    /// <summary>
    /// 设备注册后触发（锁外触发，可能在任意线程）
    /// </summary>
    event EventHandler<Abstractions.IHardwareDevice>? DeviceAdded;

    /// <summary>
    /// 设备移除后触发（锁外触发，可能在任意线程）
    /// </summary>
    event EventHandler<Abstractions.IHardwareDevice>? DeviceRemoved;

    /// <summary>
    /// 注册设备（键为 类别:名称，重复注册抛异常）
    /// </summary>
    /// <param name="device">设备实例</param>
    void Register(Abstractions.IHardwareDevice device);

    /// <summary>
    /// 按类别与名称移除设备
    /// </summary>
    /// <param name="category">硬件类别</param>
    /// <param name="name">实例名</param>
    /// <returns>是否存在并移除成功</returns>
    bool Unregister(Abstractions.HardwareCategory category, string name);

    /// <summary>
    /// 按类别与名称查找设备
    /// </summary>
    /// <param name="category">硬件类别</param>
    /// <param name="name">实例名</param>
    /// <returns>设备实例，未找到时返回 null</returns>
    Abstractions.IHardwareDevice? Get(Abstractions.HardwareCategory category, string name);
}
