using AppFramework.Module.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Module.Extensions
{
    /// <summary>
    /// 模块系统服务注册扩展。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册模块系统基础设施：用宿主集中清单（TestModules.All）构造并登记 <see cref="ITestModuleRegistry"/>，
        /// 并登记上传路由 <see cref="UploadRouter"/>、上传编排解析器 <see cref="UploadPlanProvider"/>
        /// 与测试前校验流水线 <see cref="PreTestValidationPipeline"/>。
        /// 各模块自有的 DI 由 <see cref="ITestModuleDescriptor.RegisterServices"/> 分别注册（见组合根装配）；
        /// 具体校验器（<see cref="IPreTestValidator"/>）由组合根按接入的系统追加注册，本方法不引入任何具体实现依赖。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <param name="modules">集中清单（宿主 TestModules.All）</param>
        public static IServiceCollection AddModuleSystem(
            this IServiceCollection services,
            IEnumerable<ITestModuleDescriptor> modules)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(modules);

            // 用清单快照构造注册表（避免多次解析枚举）
            TestModuleRegistry registry = new(modules);
            services.TryAddSingleton<ITestModuleRegistry>(registry);

            // 需求2/I3：上传路由（按模块绑定收窄通道；未绑定/非独占模块不变）
            services.TryAddSingleton<UploadRouter>();

            // 需求2：上传编排解析器（按 ModuleId 找模块贡献；无贡献且无独占绑定时由调用方回退全量）
            services.TryAddSingleton<UploadPlanProvider>();

            // 系统集成：测试前校验流水线（单例；未注册任何校验器时 ValidateAsync 直接放行）
            services.TryAddSingleton<PreTestValidationPipeline>();
            return services;
        }
    }
}
