#if BRANCH_FULL || BRANCH_MOTOR
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DeviceUi;
using AppFramework.ViewModels.Device;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Composition;

/// <summary>Android 设备命令页描述符，按 AndroidDevice/AdbAndroid 精确解析。</summary>
public sealed class AndroidDeviceFunctionWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    public static AndroidDeviceFunctionWindowDescriptor Instance { get; } = new();

    private AndroidDeviceFunctionWindowDescriptor()
    {
    }

    public HardwareCategory Category => HardwareCategory.AndroidDevice;

    public string? TypeId => HardwareDeviceTypes.AdbAndroid;

    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
    {
        if (device is not IAndroidDevice android)
        {
            return null;
        }

        AndroidBoardCommandGate? gate = services.GetService<AndroidBoardCommandCoordinator>()?.GetGate(android);
        return new AndroidDeviceFunctionViewModel(android, gate);
    }

    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework;component/AndroidDeviceFunctionResourceDictionary.xaml",
        UriKind.Absolute);
}
#endif
