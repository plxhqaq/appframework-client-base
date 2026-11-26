namespace AppFramework.Hardware.Addressing;

/// <summary>
/// 单个通讯物理地址及其元数据（协议无关：Modbus 寄存器号 "232"、
/// 或采集器 slave:channel 序列化串等，由所属硬件自行解释）。
/// </summary>
/// <param name="PhysicalAddress">物理地址字符串（与设备读写方法使用的地址一致）</param>
/// <param name="Access">读写权限（设备/模块声明的固定属性）</param>
/// <param name="Kind">数据类型</param>
/// <param name="DescriptionKey">地址功能描述的资源键（由 UI 层经 LanguageManager 解析后展示；可空表示无描述）。执行计划 G2-7b：不再在模块/硬件侧硬编码中文展示文本。</param>
public readonly record struct HardwareAddress(
    string PhysicalAddress,
    AddressAccess Access,
    AddressKind Kind,
    string? DescriptionKey = null);
