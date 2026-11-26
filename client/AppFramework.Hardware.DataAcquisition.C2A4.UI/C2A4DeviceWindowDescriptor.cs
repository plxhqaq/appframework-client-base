// ============================================================================
//  文件：C2A4DeviceWindowDescriptor.cs
//  说明：C2A4 采集卡自定义功能窗口描述符（Category=Collector，TypeId=C2A4 = 按类型精确覆盖页）。
//        注册表解析 (Collector,"C2A4") 精确命中，优先于采集器通用默认页 (Collector,null)。
//        页面：6 通道实时值卡片 + 采样率；单图 6 色曲线（每通道上限 20000 点）；右侧 6 开关即时隐藏/显示曲线。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.UI.ViewModels;
using AppFramework.Hardware.DeviceUi;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.DataAcquisition.C2A4.UI;

/// <summary>C2A4 采集卡自定义功能窗口描述符。</summary>
public sealed class C2A4DeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static C2A4DeviceWindowDescriptor Instance { get; } = new();

    private C2A4DeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Collector;

    /// <inheritdoc />
    public string? TypeId => HardwareDeviceTypes.C2A4;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        IDataCollectorManager collectorManager = services.GetRequiredService<IDataCollectorManager>();
        return new C2A4DeviceWindowViewModel(device, collectorManager);
    }

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.DataAcquisition.C2A4.UI;component/C2A4DeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
