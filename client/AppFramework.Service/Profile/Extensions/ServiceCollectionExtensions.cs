using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.Service.Profile.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AppFramework.Service.Profile.Extensions
{
    /// <summary>
    /// 档案系统服务注册扩展方法。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册测试档案系统（JSON 文件持久化 + 内存缓存）。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <param name="configure">选项配置（如 BaseDirectory）。多次调用各自贡献一段配置，均会生效。</param>
        /// <remarks>
        /// G6-8（B1）：档案选项不再用 <c>TryAddSingleton(options)</c> 把「某次调用即时构造好的实例」
        /// 先到先得地占位（后续调用的 configure 委托会被整体丢弃——注册期抢占）。改为经
        /// <see cref="IConfigureOptions{TOptions}"/> 管道聚合：每个 configure 各自注册为一个
        /// <see cref="IConfigureOptions{ProfileOptions}"/> 贡献项，<see cref="ProfileOptions"/> 单例
        /// 在首次解析时按注册顺序把全部委托依次应用到同一个实例，谁都不被静默丢弃。
        /// 说明：这里用 <c>AddSingleton</c>（允许同服务类型多实例并存、供 <c>GetServices</c> 枚举）而非
        /// <c>TryAddEnumerable</c>——后者按实现类型去重，会把多个同为 <see cref="ConfigureOptions{TOptions}"/>
        /// 的委托收敛成一枚、反而丢失贡献，与「都生效」的目标相悖。
        /// </remarks>
        public static IServiceCollection AddProfileSystem(this IServiceCollection services,
            Action<ProfileOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<IProfileManager, ProfileManager>();
            // G6-9（B2）：档案段注册表经接口注入 DI 消费方（ProfileManager）；
            // 默认实现逐字委托静态 ModuleProfileSectionRegistry（单一事实源），行为不变。
            services.TryAddSingleton<IModuleProfileSectionRegistry, ModuleProfileSectionRegistryService>();

            if (configure is not null)
            {
                services.AddSingleton<IConfigureOptions<ProfileOptions>>(new ConfigureOptions<ProfileOptions>(configure));
            }

            services.TryAddSingleton<ProfileOptions>(provider =>
            {
                ProfileOptions options = new();
                foreach (IConfigureOptions<ProfileOptions> configureOptions in
                             provider.GetServices<IConfigureOptions<ProfileOptions>>())
                {
                    configureOptions.Configure(options);
                }

                return options;
            });

            return services;
        }
    }
}
