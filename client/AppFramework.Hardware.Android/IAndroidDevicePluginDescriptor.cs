using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.Android;

/// <summary>Android 设备插件描述符与运行时工厂。</summary>
public interface IAndroidDevicePluginDescriptor
{
    /// <summary>插件类型标识。</summary>
    string TypeId { get; }

    /// <summary>插件显示名本地化资源键。</summary>
    string DisplayNameKey { get; }

    /// <summary>设置页动态表单与配置解析共用的参数元数据。</summary>
    IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; }

    /// <summary>注册与实例数量无关的类型级服务；默认无需注册。</summary>
    void RegisterInfrastructure(IServiceCollection services) { }

    /// <summary>按配置创建设备，不建立 ADB 连接。</summary>
    IAndroidDevice CreateAndroidDevice(IServiceProvider services, AndroidDeviceInstanceConfig config);
}
