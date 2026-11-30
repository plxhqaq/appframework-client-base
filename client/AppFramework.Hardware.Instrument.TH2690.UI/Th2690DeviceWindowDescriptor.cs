using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.Instrument.TH2690.UI;

/// <summary>TH2690 诊断功能窗口描述符（仪器类别按 TypeId 精确匹配）。</summary>
public sealed class Th2690DeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    public static Th2690DeviceWindowDescriptor Instance { get; } = new();

    private Th2690DeviceWindowDescriptor()
    {
    }

    public HardwareCategory Category => HardwareCategory.Instrument;

    public string? TypeId => HardwareDeviceTypes.TH2690;

    public bool IsImplemented => true;

    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
        => device is IInstrumentDevice instrument
            ? new Th2690DiagnosticsViewModel(
                device,
                instrument,
                services.GetService<InstrumentCommandCoordinator>() ?? InstrumentCommandCoordinator.Shared)
            : null;

    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.Instrument.TH2690.UI;component/Th2690DeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
