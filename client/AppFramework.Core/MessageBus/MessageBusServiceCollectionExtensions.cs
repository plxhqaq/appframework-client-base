using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Core.MessageBus
{
    /// <summary>
    /// 消息总线服务注册扩展方法
    /// </summary>
    public static class MessageBusServiceCollectionExtensions
    {
        /// <summary>
        /// 注册通用消息总线（单例）。
        /// 用于运动控制、PLC、状态机等子系统之间的跨系统通讯。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddMessageBus(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<IMessageBus, MessageBus>();
            return services;
        }
    }
}
