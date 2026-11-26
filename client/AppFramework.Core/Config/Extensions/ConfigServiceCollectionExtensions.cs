using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Core.Config.Extensions
{
    /// <summary>
    /// 配置服务注册扩展方法
    /// </summary>
    public static class ConfigServiceCollectionExtensions
    {
        /// <summary>
        /// 注册配置管理服务（单例），并将其设为 <see cref="ConfigManager.Instance"/>，
        /// 使依赖注入调用与静态调用共用同一份内存缓存与文件监视器。
        /// 容器释放时会自动释放该实例。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <param name="configure">配置选项委托，可为空，为空时使用默认选项（默认存储位置）</param>
        public static IServiceCollection AddConfigManager(this IServiceCollection services, Action<ConfigOptions>? configure = null)
        {
            return services.AddConfigManager(configure, out _);
        }

        /// <summary>
        /// 注册配置管理服务，并输出创建的实例，
        /// 便于在容器构建完成之前就读取配置（与 AddAppLogger、AddConfigCustom 的用法一致）。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <param name="configure">配置选项委托，可为空，为空时使用默认选项（默认存储位置）</param>
        /// <param name="configManager">创建的配置管理实例</param>
        public static IServiceCollection AddConfigManager(
            this IServiceCollection services,
            Action<ConfigOptions>? configure,
            out IConfigManager configManager)
        {
            ArgumentNullException.ThrowIfNull(services);

            ConfigOptions options = new();
            configure?.Invoke(options);

            ConfigManager instance = new(options);
            services.AddSingleton<IConfigManager>(instance);
            ConfigManager.Initialize(instance);

            configManager = instance;
            return services;
        }
    }
}
