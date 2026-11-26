namespace AppFramework.Hardware.Addressing;

/// <summary>
/// 保留逻辑地址键常量（全硬件统一的固定语义槽位）。
/// 心跳为固定预留的一对逻辑地址（读 + 写）：许多场景心跳是双向的
/// （上位机写心跳/喂狗 + 读回设备状态确认存活），两向各自可选。
/// 设备在自身 <see cref="IHardwareAddressProvider"/> 中声明这些键即与统一心跳探活联动。
/// </summary>
public static class HardwareLogicalAddress
{
    /// <summary>心跳读槽逻辑键（探活时读取该地址确认设备存活）</summary>
    public const string HeartbeatRead = "HeartbeatRead";

    /// <summary>心跳写槽逻辑键（探活时向该地址下发心跳/喂狗，双向心跳设备使用）</summary>
    public const string HeartbeatWrite = "HeartbeatWrite";
}
