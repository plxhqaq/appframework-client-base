// ============================================================================
//  文件：ServiceCollectionExtensions.cs
//  说明：绝缘耐压测试系统服务注册扩展方法。
// ============================================================================

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Module.HipotTest.Extensions
{
    /// <summary>
    /// 绝缘耐压测试系统服务注册扩展方法。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册绝缘耐压测试系统（仅本模块自有的状态机工厂）。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <remarks>
        /// 与 TorqueTest 同构：采集/PLC/状态机/数据处理/档案等共享基础设施已上移到组合根
        /// （宿主 <c>AddModuleInfrastructure</c>）统一注册一次，本方法不再重复调用；
        /// 本模块只声明自有的 <see cref="HipotTestStateMachineFactory"/>（其构造依赖
        /// IProfileManager/IStateMachineManager/IHardwareRegistry，均由共享注册提供）。
        /// 工位状态机实例在运行期由 <see cref="HipotTestStateMachineFactory.CreateStationContext"/>
        /// 与 <see cref="HipotTestStateMachineFactory.CreateMachine"/> 按工位创建
        /// （每工位一台状态机，仪表经硬件注册表在测试启动时解析）。
        /// </remarks>
        public static IServiceCollection AddHipotTestSystem(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<HipotTestStateMachineFactory>();

            return services;
        }
    }
}
