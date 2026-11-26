// ============================================================================
//  文件：ScanDeviceWindowDescriptor.cs
//  说明：扫码枪通用功能窗口描述符（Category=Scanner，TypeId=null = 类别默认页）。
//        CreateViewModel 把设备转为 IScanClient 产出内容 VM；View 由本工程的
//        隐式 DataTemplate 资源字典渲染（宿主启动时并入应用级字典）。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Hardware.Scan.UI.ViewModels;

namespace AppFramework.Hardware.Scan.UI;

/// <summary>扫码枪通用功能窗口描述符。</summary>
public sealed class ScanDeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static ScanDeviceWindowDescriptor Instance { get; } = new();

    private ScanDeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Scanner;

    /// <inheritdoc />
    public string? TypeId => null;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
        => device is IScanClient client ? new ScanDeviceWindowViewModel(client) : null;

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.Scan.UI;component/ScanDeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
