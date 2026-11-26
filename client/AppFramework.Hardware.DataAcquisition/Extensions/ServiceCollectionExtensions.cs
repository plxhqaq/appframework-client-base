
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.EventBus;
using AppFramework.Hardware.DataAcquisition.Manager;
using AppFramework.Hardware.DataAcquisition.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Hardware.DataAcquisition.Extensions
{
    /// <summary>
    /// 数据采集框架的服务注册扩展方法。
    /// 仅注册与实例数量无关的基础设施；具体采集器实例由插件描述符
    /// （<see cref="Plugins.ICollectorPluginDescriptor.CreateCollector"/>）在运行时按配置创建。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册数据采集框架的基础设施服务（事件总线、管理器与通道服务）。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddDataAcquisition(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            // 开放泛型注册：每种 T 自动获得独立的 DataEventBus<T> 单例
            services.TryAddSingleton(typeof(IDataEventBus<>), typeof(DataEventBus<>));

            // 管理器单例
            services.TryAddSingleton<DataCollectorManager>();
            services.TryAddSingleton<IDataCollectorManager>(provider => provider.GetRequiredService<DataCollectorManager>());

            // 通道换算表服务：维护「采集器 + 通道」维度的换算系数与软件清零值
            services.TryAddSingleton<IChannelScalingService, ChannelScalingService>();

            // 通道清零服务：硬件清零不支持时回退软件清零（软件清零值持久化配置文件）
            services.TryAddSingleton<IChannelZeroService, ChannelZeroService>();

            // 通用换算层缺省兜底：数据类型未注册换算实现时直通（各采集器插件可按类型覆盖注册）
            services.TryAddSingleton(typeof(IScalingLayer<>), typeof(NullScalingLayer<>));

            return services;
        }
    }
}
