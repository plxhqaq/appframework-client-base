// ============================================================================
//  文件：DeviceFunctionWindowRegistry.cs
//  说明：设备功能窗口注册表默认实现。构造入参为描述符清单（宿主组合根集中提供），
//        按 (Category, TypeId) 建索引；TypeId 用 OrdinalIgnoreCase 匹配
//        （与硬件类型常量比较口径一致）。Resolve 先精确后回落类别默认页。
// ============================================================================

using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.DeviceUi;

/// <summary>
/// <see cref="IDeviceFunctionWindowRegistry"/> 的默认实现（只读索引，线程安全）。
/// </summary>
public sealed class DeviceFunctionWindowRegistry : IDeviceFunctionWindowRegistry
{
    // 键：Category + (TypeId ?? null)。同键后到覆盖先到（清单顺序即优先级，一般不重复）。
    // TypeId 用 OrdinalIgnoreCase（与硬件类型常量比较口径一致）。
    private readonly Dictionary<(HardwareCategory, string?), IDeviceFunctionWindowDescriptor> _exact =
        new(KeyComparer.Instance);
    private readonly Dictionary<HardwareCategory, IDeviceFunctionWindowDescriptor> _defaults = new();

    /// <summary>用描述符清单构造注册表（null 项忽略）</summary>
    public DeviceFunctionWindowRegistry(IEnumerable<IDeviceFunctionWindowDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        foreach (IDeviceFunctionWindowDescriptor descriptor in descriptors)
        {
            if (descriptor is null)
            {
                continue;
            }

            if (descriptor.TypeId is null)
            {
                _defaults[descriptor.Category] = descriptor;
            }
            else
            {
                _exact[(descriptor.Category, descriptor.TypeId)] = descriptor;
            }
        }
    }

    /// <inheritdoc />
    public IDeviceFunctionWindowDescriptor? Resolve(HardwareCategory category, string? typeId)
    {
        // 1) 精确覆盖：命中 IsImplemented 的描述符才算数，否则继续回落默认页
        if (typeId is not null
            && _exact.TryGetValue((category, typeId), out IDeviceFunctionWindowDescriptor? exact)
            && exact.IsImplemented)
        {
            return exact;
        }

        // 2) 类别默认页
        return _defaults.TryGetValue(category, out IDeviceFunctionWindowDescriptor? fallback) && fallback.IsImplemented
            ? fallback
            : null;
    }

    /// <summary>(Category, TypeId) 组合键比较器：类别按值、TypeId 忽略大小写（null 亦可比较）。</summary>
    private sealed class KeyComparer : IEqualityComparer<(HardwareCategory Category, string? TypeId)>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals((HardwareCategory, string?) x, (HardwareCategory, string?) y)
            => x.Item1 == y.Item1
            && string.Equals(x.Item2, y.Item2, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((HardwareCategory, string?) obj)
        {
            HashCode code = new();
            code.Add(obj.Item1);
            if (obj.Item2 is not null)
            {
                code.Add(obj.Item2.GetHashCode(StringComparison.OrdinalIgnoreCase));
            }

            return code.ToHashCode();
        }
    }
}
