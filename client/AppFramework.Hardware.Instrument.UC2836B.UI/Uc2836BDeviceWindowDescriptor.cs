// ============================================================================
//  文件：Uc2836BDeviceWindowDescriptor.cs
//  说明：LCR 功能窗口描述符（Category=Instrument、TypeId=UC2836B 精确覆盖）。
//        CreateViewModel 把设备转为 IInstrumentDevice 产出「自由命令控制台」内容 VM；
//        View 由本工程的隐式 DataTemplate 资源字典渲染（宿主启动时并入应用级字典）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.UC2836B.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.Instrument.UC2836B.UI;

/// <summary>优策 UC2836B 功能窗口描述符（仪器类别按 TypeId 精确匹配）。</summary>
public sealed class Uc2836BDeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static Uc2836BDeviceWindowDescriptor Instance { get; } = new();

    private Uc2836BDeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Instrument;

    /// <inheritdoc />
    public string? TypeId => HardwareDeviceTypes.UC2836B;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
        => device is IInstrumentDevice instrument
            ? new Uc2836BConsoleViewModel(
                device,
                instrument,
                services.GetService<InstrumentCommandCoordinator>() ?? InstrumentCommandCoordinator.Shared)
            : null;

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.Instrument.UC2836B.UI;component/Uc2836BDeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
