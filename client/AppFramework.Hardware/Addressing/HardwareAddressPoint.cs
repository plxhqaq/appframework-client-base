namespace AppFramework.Hardware.Addressing;

/// <summary>
/// 单个地址点声明：逻辑键 → 物理地址（含权限/类型元数据）。
/// 逻辑键在提供者内唯一（如 "CollectFlag"、保留键 <see cref="HardwareLogicalAddress.HeartbeatRead"/>）。
/// </summary>
/// <param name="LogicalKey">逻辑键（提供者内唯一，业务代码按语义引用）</param>
/// <param name="Address">物理地址及元数据</param>
public readonly record struct HardwareAddressPoint(string LogicalKey, HardwareAddress Address)
{
    /// <summary>
    /// 展开构造（等价于 <c>new HardwareAddressPoint(key, new HardwareAddress(...))</c>，
    /// 便于声明侧逐参书写）。
    /// </summary>
    /// <param name="logicalKey">逻辑键</param>
    /// <param name="physicalAddress">物理地址字符串</param>
    /// <param name="access">读写权限</param>
    /// <param name="kind">数据类型</param>
    /// <param name="descriptionKey">地址功能描述的资源键（可空；由 UI 层经 LanguageManager 解析）</param>
    public HardwareAddressPoint(
        string logicalKey,
        string physicalAddress,
        AddressAccess access,
        AddressKind kind,
        string? descriptionKey = null)
        : this(logicalKey, new HardwareAddress(physicalAddress, access, kind, descriptionKey))
    {
    }
}
