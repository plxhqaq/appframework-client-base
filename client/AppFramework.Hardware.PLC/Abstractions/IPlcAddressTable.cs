using AppFramework.Hardware.Addressing;

namespace AppFramework.Hardware.PLC.Abstractions
{
    /// <summary>
    /// PLC 地址表标记接口：通用 <see cref="IHardwareAddressProvider"/> 的 PLC 语义特化
    /// （逻辑键 → 物理寄存器地址，含读写权限与数据类型）。
    /// 仅用于封顶模块描述符 / Context / 守卫的签名（AddressTableFactory、
    /// UpdateAddressTable 等维持不变），不新增任何成员。
    /// 固定心跳读/写逻辑键（<see cref="HardwareLogicalAddress.HeartbeatRead"/> /
    /// <see cref="HardwareLogicalAddress.HeartbeatWrite"/>）属设备级地址，由硬件自身声明。
    /// </summary>
    public interface IPlcAddressTable : IHardwareAddressProvider
    {
    }
}
