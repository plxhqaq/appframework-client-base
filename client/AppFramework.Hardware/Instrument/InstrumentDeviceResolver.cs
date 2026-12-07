using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;

namespace AppFramework.Hardware.Instrument;

/// <summary>
/// 仪器按具体类型解析：模块只能从白名单内的仪表实现中选择，绑定名只在该类型集合内匹配。
/// </summary>
public static class InstrumentDeviceResolver
{
    public static IInstrumentDevice? Resolve(
        IHardwareRegistry registry,
        string? boundName,
        string requiredTypeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredTypeId);
        IReadOnlyList<IInstrumentDevice> matches = FindAllowed(registry, requiredTypeId);
        return Resolve(matches, boundName);
    }

    public static IInstrumentDevice? Resolve(
        IHardwareRegistry registry,
        string? boundName,
        IReadOnlySet<string>? allowedTypeIds)
    {
        IReadOnlyList<IInstrumentDevice> matches = FindAllowed(registry, allowedTypeIds);
        return Resolve(matches, boundName);
    }

    public static IReadOnlyList<IInstrumentDevice> FindAllowed(
        IHardwareRegistry registry,
        string requiredTypeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requiredTypeId);
        ArgumentNullException.ThrowIfNull(registry);
        return
        [
            .. registry.Devices.OfType<IInstrumentDevice>()
                .Where(device => device.Category == HardwareCategory.Instrument
                    && string.Equals(device.TypeId, requiredTypeId, StringComparison.OrdinalIgnoreCase))
        ];
    }

    public static IReadOnlyList<IInstrumentDevice> FindAllowed(
        IHardwareRegistry registry,
        IReadOnlySet<string>? allowedTypeIds)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (allowedTypeIds is { Count: 0 })
        {
            return [];
        }

        return
        [
            .. registry.Devices.OfType<IInstrumentDevice>()
                .Where(device => device.Category == HardwareCategory.Instrument
                    && IsTypeAllowed(device.TypeId, allowedTypeIds))
        ];
    }

    public static bool IsTypeAllowed(string typeId, IReadOnlySet<string>? allowedTypeIds)
        => allowedTypeIds is null
            || allowedTypeIds.Contains(typeId, StringComparer.OrdinalIgnoreCase);

    private static IInstrumentDevice? Resolve(
        IReadOnlyList<IInstrumentDevice> matches,
        string? boundName)
    {
        if (!string.IsNullOrWhiteSpace(boundName))
        {
            IInstrumentDevice? bound = matches.FirstOrDefault(device =>
                string.Equals(device.Name, boundName, StringComparison.OrdinalIgnoreCase));
            if (bound is not null)
            {
                return bound;
            }

            // 绑定了名字却找不到：仍按既有行为回退到同类型首台，但必须留痕——
            // 静默回退会让工位用到另一台同型仪表，现场几乎无法归因。
            IInstrumentDevice? fallback = matches.FirstOrDefault();
            if (fallback is not null)
            {
                AppFramework.Core.LogHelper.AppLogger.Warn(
                    $"未找到绑定仪表「{boundName}」，已回退到同类型仪表「{fallback.Name}」；请核对工位硬件绑定。",
                    "Hardware",
                    category: AppFramework.Core.LogHelper.Model.LogCategory.Device);
            }

            return fallback;
        }

        return matches.FirstOrDefault();
    }
}
