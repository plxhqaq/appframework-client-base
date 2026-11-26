// ============================================================================
//  文件：IDeviceFunctionWindowDescriptor.cs
//  说明：设备功能窗口描述符（宿主侧「打开设备功能窗口」能力的注册契约）。
//        与 ITestModuleDescriptor 同构但面向硬件类别：每个硬件类别一个默认描述符
//        （TypeId=null），具体实现可按 TypeId 精确覆盖（如 FY072 自定义页）。
//        本契约为 WPF-free（置于 AppFramework.Hardware），CreateViewModel 返回 object?、
//        ResourceDictionaryUri 为 System.Uri，均不引入 WPF 依赖；真正的 Window/DataTemplate
//        由各 .UI 工程（net8.0-windows + UseWPF）实现，宿主在组合根集中装配。
// ============================================================================

using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.DeviceUi;

/// <summary>
/// 设备功能窗口描述符。宿主设备卡片按 (Category, TypeId) 经
/// <see cref="IDeviceFunctionWindowRegistry"/> 解析出本描述符，判断是否可打开功能窗口，
/// 并调用 <see cref="CreateViewModel"/> 产出内容 VM、靠 <see cref="ResourceDictionaryUri"/>
/// 声明的隐式 DataTemplate 渲染为 View。
/// </summary>
public interface IDeviceFunctionWindowDescriptor
{
    /// <summary>硬件类别（默认描述符与覆盖描述符都必须声明，注册表按此分组）</summary>
    HardwareCategory Category { get; }

    /// <summary>
    /// 插件类型标识（与 <c>HardwareDeviceTypes</c> 常量匹配）。
    /// null = 本类别的默认通用页；非 null = 按 TypeId 精确覆盖默认页。
    /// </summary>
    string? TypeId { get; }

    /// <summary>
    /// 是否已实现（控制卡等预留类别返回 false 或不登记，卡片据此隐藏「打开功能窗口」按钮）。
    /// </summary>
    bool IsImplemented => true;

    /// <summary>
    /// 创建功能窗口内容 ViewModel（返回 null 表示无内容）。
    /// </summary>
    /// <param name="device">目标硬件设备实例</param>
    /// <param name="services">宿主服务提供者（页内按需解析依赖，如扫码/采集/PLC 管理器）</param>
    object? CreateViewModel(IHardwareDevice device, IServiceProvider services);

    /// <summary>
    /// 隐式 DataTemplate 字典地址（内容 VM → View）；宿主启动时并入应用级资源字典。
    /// null = 无独立字典（此时须由其他方式提供 VM→View 模板，一般不出现）。
    /// </summary>
    Uri? ResourceDictionaryUri { get; }
}
