// ============================================================================
//  文件：ServiceCollectionExtensions.cs
//  说明：扭力测试系统服务注册扩展方法。
// ============================================================================

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Module.TorqueTest.Extensions
{
    /// <summary>
    /// 扭力测试系统服务注册扩展方法。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册扭力测试系统（仅本模块自有的状态机工厂）。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <remarks>
        /// G6-8（B1）：采集/PLC/状态机/数据处理/档案这 6 项共享基础设施已上移到组合根
        /// （宿主 <c>AddModuleInfrastructure</c>）统一注册一次，本方法不再重复调用；
        /// 本模块只声明自有的 <see cref="TorqueTestStateMachineFactory"/>。
        /// 工位状态机实例在运行期由 <see cref="TorqueTestStateMachineFactory.CreateStationContext"/>
        /// 与 <see cref="TorqueTestStateMachineFactory.CreateMachine"/> 按工位创建（每工位一台状态机，须先注册 PLC 客户端与数据采集器）；
        /// 其中上下文由编排层的每工位 DI 状态容器以 Scoped 服务承载（G7-7 选项②）。
        /// </remarks>
        public static IServiceCollection AddTorqueTestSystem(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<TorqueTestStateMachineFactory>();

            return services;
        }
    }
}
