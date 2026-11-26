// ============================================================================
//  文件：Th2518A30DeviceWindowDescriptor.cs
//  说明：TH2518A-30 功能窗口描述符（Category=Instrument、TypeId=TH2518A30 精确覆盖）。
//        CreateViewModel 把设备转为 IInstrumentDevice 产出「自由命令控制台」内容 VM；
//        View 由本工程的隐式 DataTemplate 资源字典渲染（宿主启动时并入应用级字典）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2518A30.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.Instrument.TH2518A30.UI;

/// <summary>TH2518A-30 功能窗口描述符（仪器类别按 TypeId 精确匹配）。</summary>
public sealed class Th2518A30DeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static Th2518A30DeviceWindowDescriptor Instance { get; } = new();

    private Th2518A30DeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Instrument;

    /// <inheritdoc />
    public string? TypeId => HardwareDeviceTypes.TH2518A30;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
        => device is IInstrumentDevice instrument
            ? new Th2518A30ConsoleViewModel(
                device,
                instrument,
                services.GetService<InstrumentCommandCoordinator>() ?? InstrumentCommandCoordinator.Shared)
            : null;

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.Instrument.TH2518A30.UI;component/Th2518A30DeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
