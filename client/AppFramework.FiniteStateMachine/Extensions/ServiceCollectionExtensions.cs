using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Manager;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.FiniteStateMachine.Extensions
{
    /// <summary>
    /// 状态机服务注册扩展方法
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册状态机基础设施（状态机管理器单例）。具体状态机由各模块工厂直接构建并注册到管理器。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddFiniteStateMachine(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<StateMachineManager>();
            services.TryAddSingleton<IStateMachineManager>(provider => provider.GetRequiredService<StateMachineManager>());

            return services;
        }
    }
}
