
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.DataAcquisition.Plugins
{
    /// <summary>
    /// 采集器插件描述符：声明插件元数据（类型标识/显示名/通道/连接参数），
    /// 并提供类型级基础设施注册入口与运行时工厂（按配置创建采集器实例）。
    /// 新增采集器类型时实现本接口，并在 App 层插件清单挂接其静态单例。
    /// </summary>
    public interface ICollectorPluginDescriptor
    {
        /// <summary>插件类型标识（与 CollectorConfig.TypeId 匹配，见 HardwareDeviceTypes）</summary>
        string TypeId { get; }

        /// <summary>本地化显示名资源键（如 HSW_PluginFy072）</summary>
        string DisplayNameKey { get; }

        /// <summary>
        /// 插件声明的数据通道列表（展示与补足优先顺序；工位 X/Y 轴角色由
        /// <see cref="ChannelDescriptor.Quantity"/> 决定，经 <see cref="StationChannelResolver"/> 排序后落地）
        /// </summary>
        IReadOnlyList<ChannelDescriptor> Channels { get; }

        /// <summary>插件声明的连接参数元数据列表（设置页动态表单与运行时解析依据）</summary>
        IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; }

        /// <summary>
        /// 装配阶段：注册与实例数量无关的类型级服务（如 IScalingLayer&lt;T&gt;、ICollectorChannelSource）。
        /// 由 App 层在 ConfigureServices 中对每个插件单例调用一次；默认无注册。
        /// </summary>
        /// <param name="services">服务集合</param>
        void RegisterInfrastructure(IServiceCollection services) { }

        /// <summary>
        /// 运行时工厂：按配置创建采集器实例（含数据管道组装），不建立连接。
        /// 由硬件引导服务在初始化与热重载时逐实例调用。
        /// </summary>
        /// <param name="services">服务提供者（解析事件总线/换算层等基础设施）</param>
        /// <param name="config">采集器实例配置（名称 + 连接参数字典）</param>
        IDataCollector CreateCollector(IServiceProvider services, CollectorConfig config);
    }
}
