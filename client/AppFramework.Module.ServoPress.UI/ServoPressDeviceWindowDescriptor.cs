// ============================================================================
//  文件：ServoPressDeviceWindowDescriptor.cs
//  说明：伺服压机通用功能窗口描述符（Category=ServoPress，TypeId=null = 类别默认页）。
//        CreateViewModel 从 DI 解析工位运行时枚举与模块注册表，产出内容 VM；
//        页面据此聚合所有引用本压机实例的工位地址表，走压机专用 IServoPressTransport 做
//        1s 读刷新与按类型写回（仅显示声明地址表内的功能地址，保留地址不出现）。
//        内容 VM→View 的隐式 DataTemplate 复用 ServoPressModuleResourceDictionary。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Module;
using AppFramework.Module.ServoPress.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.ServoPress.UI;

/// <summary>伺服压机通用功能窗口描述符。</summary>
public sealed class ServoPressDeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static ServoPressDeviceWindowDescriptor Instance { get; } = new();

    private ServoPressDeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.ServoPress;

    /// <inheritdoc />
    public string? TypeId => null;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return new ServoPressDeviceWindowViewModel(
            device,
            services.GetRequiredService<IStationRuntimeProvider>(),
            services.GetRequiredService<ITestModuleRegistry>());
    }

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Module.ServoPress.UI;component/ServoPressModuleResourceDictionary.xaml",
        UriKind.Absolute);
}
