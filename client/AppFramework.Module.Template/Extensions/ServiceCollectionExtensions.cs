// ============================================================================
//  文件：ServiceCollectionExtensions.cs
//  说明：模板模块自有 DI 注册入口。描述符 RegisterServices 内部调本扩展。
//        样板模块调 AddTorqueTestSystem()（注册状态机工厂/上下文/服务）；本模板给出等价最小骨架。
// ============================================================================

using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.Template.Extensions
{
    /// <summary>模板模块 DI 注册扩展。</summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册本模块自有的服务（状态机工厂、上下文、领域服务等）。
        /// 由 <see cref="TemplateModuleDescriptor.RegisterServices"/> 调用。
        /// </summary>
        public static IServiceCollection AddTemplateModuleSystem(this IServiceCollection services)
        {
            // TODO: 注册本模块服务，例如：
            // services.AddSingleton<TemplateStateMachineFactory>();
            // services.AddScoped<TemplateContext>();
            return services;
        }
    }
}
