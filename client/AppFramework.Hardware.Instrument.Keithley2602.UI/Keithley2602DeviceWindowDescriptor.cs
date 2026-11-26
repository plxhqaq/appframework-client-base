// ============================================================================
//  文件：Keithley2602DeviceWindowDescriptor.cs
//  说明：Keithley 2602 功能窗口描述符（Category=Instrument、TypeId=Keithley2602 精确覆盖）。
//        CreateViewModel 把设备转为 IInstrumentDevice 产出「自由命令控制台」内容 VM；
//        View 由本工程的隐式 DataTemplate 资源字典渲染（宿主启动时并入应用级字典）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.Keithley2602.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.Instrument.Keithley2602.UI;

/// <summary>Keithley 2602 功能窗口描述符（仪器类别按 TypeId 精确匹配）。</summary>
public sealed class Keithley2602DeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static Keithley2602DeviceWindowDescriptor Instance { get; } = new();

    private Keithley2602DeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Instrument;

    /// <inheritdoc />
    public string? TypeId => HardwareDeviceTypes.Keithley2602;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
        => device is IInstrumentDevice instrument
            ? new Keithley2602ConsoleViewModel(
                device,
                instrument,
                services.GetService<InstrumentCommandCoordinator>() ?? InstrumentCommandCoordinator.Shared)
            : null;

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.Instrument.Keithley2602.UI;component/Keithley2602DeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
