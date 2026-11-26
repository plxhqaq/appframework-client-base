// ============================================================================
//  文件：Fy072DeviceWindowDescriptor.cs
//  说明：FY072 采集盒自定义功能窗口描述符（Category=Collector，TypeId=FY072 = 按类型精确覆盖页）。
//        注册表解析 (Collector,"FY072") 精确命中，优先于采集器通用默认页 (Collector,null)。
//        页面自 ForceDisplacementBoxTool 移植：力-位移实时波形（编码器 X / 重量 Y）+ UDP 清零/报警值
//        + Modbus-RTU 参数配置（复用 Fy072UdpCollector / Fy072ModbusRtuClient）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.FY072.UI.ViewModels;
using AppFramework.Hardware.DeviceUi;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.DataAcquisition.FY072.UI;

/// <summary>FY072 采集盒自定义功能窗口描述符。</summary>
public sealed class Fy072DeviceWindowDescriptor : IDeviceFunctionWindowDescriptor
{
    /// <summary>共享单例（供宿主集中清单引用）</summary>
    public static Fy072DeviceWindowDescriptor Instance { get; } = new();

    private Fy072DeviceWindowDescriptor()
    {
    }

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Collector;

    /// <inheritdoc />
    public string? TypeId => HardwareDeviceTypes.Fy072;

    /// <inheritdoc />
    public bool IsImplemented => true;

    /// <inheritdoc />
    public object? CreateViewModel(IHardwareDevice device, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        IDataCollectorManager collectorManager = services.GetRequiredService<IDataCollectorManager>();
        return new Fy072DeviceWindowViewModel(device, collectorManager);
    }

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Hardware.DataAcquisition.FY072.UI;component/Fy072DeviceWindowResourceDictionary.xaml",
        UriKind.Absolute);
}
