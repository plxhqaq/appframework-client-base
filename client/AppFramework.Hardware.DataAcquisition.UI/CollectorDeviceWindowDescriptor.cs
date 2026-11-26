// ============================================================================
//  文件：CollectorDeviceWindowDescriptor.cs
//  说明：采集器通用功能窗口描述符（Category=Collector，TypeId=null = 类别默认页）。
//        CreateViewModel 从 DI 解析采集器插件描述符与原始值快照源，产出内容 VM。
//        具体采集器（如 FY072）可另注册按 TypeId 精确覆盖的自定义页（优先级更高）。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.DataAcquisition.UI.ViewModels;
using AppFramework.Hardware.DeviceUi;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.DataAcquisition.UI;

/// <summary>采集器通用功能窗口描述符。</summary>
public sealed class CollectorDeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static CollectorDeviceWindowDescriptor Instance { get; } = new();

    private CollectorDeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Collector;

    /// <inheritdoc />
    public string? TypeId => null;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return new CollectorDeviceWindowViewModel(
            device,
            services.GetServices<ICollectorPluginDescriptor>(),
            services.GetServices<IRawCollectorSnapshotSource>());
    }

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.DataAcquisition.UI;component/CollectorDeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
