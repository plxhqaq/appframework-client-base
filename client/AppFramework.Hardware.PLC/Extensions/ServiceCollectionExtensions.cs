
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Manager;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Hardware.PLC.Extensions
{
    /// <summary>
    /// PLC 通讯服务注册扩展方法。
    /// 仅注册与实例数量无关的基础设施；具体 PLC 客户端实例由插件描述符
    /// （<see cref="Plugins.IPlcPluginDescriptor.CreatePlc"/>）在运行时按配置创建。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册 PLC 通讯基础设施（PLC 管理器单例）。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddPlcCommunication(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<PlcManager>();
            services.TryAddSingleton<IPlcManager>(provider => provider.GetRequiredService<PlcManager>());

            return services;
        }
    }
}
