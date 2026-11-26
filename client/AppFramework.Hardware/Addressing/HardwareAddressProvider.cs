namespace AppFramework.Hardware.Addressing;

/// <summary>
/// 通用不可变地址提供者默认实现：构造期把地址点编译为逻辑键/物理地址两张 Ordinal 字典
/// （正/反双向 O(1)），之后只读无锁。
/// 逻辑键重复时后声明者生效；物理地址重复时后声明者生效（沿用旧 PlcAddressTable 语义）。
/// 构造时分别记录 <see cref="HardwareLogicalAddress.HeartbeatRead"/> /
/// <see cref="HardwareLogicalAddress.HeartbeatWrite"/> 键的点为心跳读/写槽（各自可缺省）。
/// </summary>
public sealed class HardwareAddressProvider : IHardwareAddressProvider
{
    private readonly Dictionary<string, HardwareAddressPoint> _byLogicalKey;
    private readonly Dictionary<string, HardwareAddressPoint> _byPhysicalAddress;
    private readonly HardwareAddress? _heartbeatRead;
    private readonly HardwareAddress? _heartbeatWrite;

    /// <param name="points">地址点集合（键/地址重复时后声明者生效）</param>
    public HardwareAddressProvider(IEnumerable<HardwareAddressPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        Points = [.. points];
        _byLogicalKey = new Dictionary<string, HardwareAddressPoint>(StringComparer.Ordinal);
        _byPhysicalAddress = new Dictionary<string, HardwareAddressPoint>(StringComparer.Ordinal);
        foreach (HardwareAddressPoint point in Points)
        {
            _byLogicalKey[point.LogicalKey] = point;
            _byPhysicalAddress[point.Address.PhysicalAddress] = point;
        }

        if (_byLogicalKey.TryGetValue(HardwareLogicalAddress.HeartbeatRead, out HardwareAddressPoint hbRead))
        {
            _heartbeatRead = hbRead.Address;
        }
        if (_byLogicalKey.TryGetValue(HardwareLogicalAddress.HeartbeatWrite, out HardwareAddressPoint hbWrite))
        {
            _heartbeatWrite = hbWrite.Address;
        }
    }

    /// <inheritdoc />
    public int Count => Points.Count;

    /// <inheritdoc />
    public IReadOnlyList<HardwareAddressPoint> Points { get; }

    /// <inheritdoc />
    public bool TryResolve(string logicalKey, out HardwareAddressPoint point)
    {
        return _byLogicalKey.TryGetValue(logicalKey, out point);
    }

    /// <inheritdoc />
    public bool TryResolveByAddress(string physicalAddress, out HardwareAddressPoint point)
    {
        return _byPhysicalAddress.TryGetValue(physicalAddress, out point);
    }

    /// <inheritdoc />
    public bool TryGetHeartbeatRead(out HardwareAddress address)
    {
        address = _heartbeatRead ?? default;
        return _heartbeatRead is not null;
    }

    /// <inheritdoc />
    public bool TryGetHeartbeatWrite(out HardwareAddress address)
    {
        address = _heartbeatWrite ?? default;
        return _heartbeatWrite is not null;
    }
}
