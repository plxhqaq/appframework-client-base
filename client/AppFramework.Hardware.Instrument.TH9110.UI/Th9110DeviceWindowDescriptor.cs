// ============================================================================
//  文件：Th9110DeviceWindowDescriptor.cs
//  说明：TH9110 功能窗口描述符（Category=Instrument、TypeId=TH9110 精确覆盖）。
//        CreateViewModel 把设备转为 IInstrumentDevice 产出「仪器参数查询」内容 VM；
//        View 由本工程的隐式 DataTemplate 资源字典渲染（宿主启动时并入应用级字典）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH9110.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.Instrument.TH9110.UI;

/// <summary>TH9110 功能窗口描述符（仪器类别按 TypeId 精确匹配）。</summary>
public sealed class Th9110DeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static Th9110DeviceWindowDescriptor Instance { get; } = new();

    private Th9110DeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Instrument;

    /// <inheritdoc />
    public string? TypeId => HardwareDeviceTypes.TH9110;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
        => device is IInstrumentDevice instrument
            ? new Th9110PanelViewModel(
                device,
                instrument,
                services.GetService<InstrumentCommandCoordinator>() ?? InstrumentCommandCoordinator.Shared)
            : null;

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.Instrument.TH9110.UI;component/Th9110DeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
