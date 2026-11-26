// ============================================================================
//  文件：IServoPressPluginDescriptor.cs
//  说明：伺服压机插件描述符（对标 IPlcPluginDescriptor / IInstrumentPluginDescriptor）：
//        声明插件元数据（类型标识/显示名/连接参数元数据），提供类型级基础设施
//        注册入口与运行时工厂（按配置创建伺服压机设备实例）。
//        新增压机类型时实现本接口，并在 App 层插件清单挂接其静态单例。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.PLC.ServoPress;

/// <summary>
/// 伺服压机插件描述符：声明插件元数据（类型标识/显示名/连接参数元数据），
/// 并提供类型级基础设施注册入口与运行时工厂（按配置创建伺服压机实例）。
/// </summary>
public interface IServoPressPluginDescriptor
{
    /// <summary>插件类型标识（与 <see cref="ServoPressInstanceConfig.TypeId"/> 匹配，见 HardwareDeviceTypes）</summary>
    string TypeId { get; }

    /// <summary>本地化显示名资源键（如 HSW_PluginXinjeHpfServoPress）</summary>
    string DisplayNameKey { get; }

    /// <summary>插件声明的连接参数元数据列表（设置页动态表单与运行时解析依据）</summary>
    IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; }

    /// <summary>
    /// 装配阶段：注册与实例数量无关的类型级服务。由 App 层在 ConfigureServices 中
    /// 对每个插件单例调用一次；默认无注册。
    /// </summary>
    /// <param name="services">服务集合</param>
    void RegisterInfrastructure(IServiceCollection services) { }

    /// <summary>
    /// 运行时工厂：按配置创建伺服压机设备实例，不建立连接。
    /// 由硬件引导服务在初始化与热重载时逐实例调用。
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="config">伺服压机实例配置（名称 + 连接参数字典 + 参数负载）</param>
    IServoPressDevice CreateServoPress(IServiceProvider services, ServoPressInstanceConfig config);
}
