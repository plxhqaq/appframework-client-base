namespace AppFramework.Hardware.Addressing;

/// <summary>
/// 硬件通讯地址提供者契约：逻辑键 → 物理地址的只读声明集合（覆盖所有硬件）。
/// 设备经 <see cref="Abstractions.IHardwareDevice.CommAddresses"/> 暴露自身地址表；
/// 实现须为不可变或线程安全发布（热重绑时整体替换实例）。
/// 固定预留心跳读/写两个逻辑键（<see cref="HardwareLogicalAddress.HeartbeatRead"/> /
/// <see cref="HardwareLogicalAddress.HeartbeatWrite"/>），声明即与统一心跳探活联动。
/// </summary>
public interface IHardwareAddressProvider
{
    /// <summary>地址点数量</summary>
    int Count { get; }

    /// <summary>全部地址点（顺序与声明一致）</summary>
    IReadOnlyList<HardwareAddressPoint> Points { get; }

    /// <summary>按逻辑键解析地址点（业务/状态机按语义取物理地址，须为 O(1) 查找）</summary>
    /// <param name="logicalKey">逻辑键</param>
    /// <param name="point">命中的地址点</param>
    /// <returns>是否命中</returns>
    bool TryResolve(string logicalKey, out HardwareAddressPoint point);

    /// <summary>按物理地址解析地址点（权限守卫拦截入口，须为 O(1) 查找）</summary>
    /// <param name="physicalAddress">物理地址字符串</param>
    /// <param name="point">命中的地址点</param>
    /// <returns>是否命中</returns>
    bool TryResolveByAddress(string physicalAddress, out HardwareAddressPoint point);

    /// <summary>取固定心跳读槽地址（确认设备存活；未声明返回 false）</summary>
    /// <param name="address">心跳读地址</param>
    /// <returns>是否声明了心跳读地址</returns>
    bool TryGetHeartbeatRead(out HardwareAddress address);

    /// <summary>取固定心跳写槽地址（上位机下发心跳/喂狗，双向心跳用；未声明返回 false）</summary>
    /// <param name="address">心跳写地址</param>
    /// <returns>是否声明了心跳写地址</returns>
    bool TryGetHeartbeatWrite(out HardwareAddress address);
}
