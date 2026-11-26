// ============================================================================
//  文件：IDeviceFunctionWindowRegistry.cs
//  说明：设备功能窗口注册表契约。宿主卡片按 (Category, TypeId) 解析描述符：
//        先精确匹配 (Category, TypeId)，未命中回落到该类别默认 (Category, null)。
// ============================================================================

using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.DeviceUi;

/// <summary>
/// 设备功能窗口注册表：把硬件类别 / 类型标识解析为对应的功能窗口描述符。
/// </summary>
public interface IDeviceFunctionWindowRegistry
{
    /// <summary>
    /// 解析功能窗口描述符。
    /// </summary>
    /// <param name="category">硬件类别</param>
    /// <param name="typeId">插件类型标识（可空；命中精确覆盖优先，否则回落类别默认页）</param>
    /// <returns>匹配的描述符；无任何匹配时返回 null</returns>
    IDeviceFunctionWindowDescriptor? Resolve(HardwareCategory category, string? typeId);
}
