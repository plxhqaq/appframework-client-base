using AppFramework.Hardware.ControlCard.Abstractions;
using AppFramework.Hardware.ControlCard.Manager;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Hardware.ControlCard.Extensions
{
    /// <summary>
    /// 运动控制服务注册扩展方法
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册运动控制基础设施（控制卡管理器单例）。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddMotionControl(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<MotionControlCardManager>();
            services.TryAddSingleton<IMotionControlCardManager>(provider => provider.GetRequiredService<MotionControlCardManager>());

            return services;
        }
    }
}
