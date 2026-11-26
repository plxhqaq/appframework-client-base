// ============================================================================
//  文件：PlcDeviceWindowDescriptor.cs
//  说明：PLC 通用功能窗口描述符（Category=Plc，TypeId=null = 类别默认页）。
//        CreateViewModel 从 DI 解析 PLC 管理器、工位运行时枚举与模块注册表，产出内容 VM；
//        页面据此聚合所有引用本 PLC 实例的工位地址表并做 1s 读刷新与按类型写回。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.UI.ViewModels;
using AppFramework.Module;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.PLC.UI;

/// <summary>PLC 通用功能窗口描述符。</summary>
public sealed class PlcDeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static PlcDeviceWindowDescriptor Instance { get; } = new();

    private PlcDeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Plc;

    /// <inheritdoc />
    public string? TypeId => null;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return new PlcDeviceWindowViewModel(
            device,
            services.GetRequiredService<IPlcManager>(),
            services.GetRequiredService<IStationRuntimeProvider>(),
            services.GetRequiredService<ITestModuleRegistry>());
    }

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.PLC.UI;component/PlcDeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
