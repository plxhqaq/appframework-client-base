using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Service;
using AppFramework.Core.Utils;
using AppFramework.Service.Cache;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Communication.Mqtt.Extensions
{
    /// <summary>
    /// MQTT 上传客户端的注册扩展方法。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册 MQTT 上传客户端。
        /// 建议先调用 AddAppLogger 与 AddConfigManager 注册日志与配置服务；
        /// 若未注册，此处会补上默认实现以保证可独立运行。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddMqttUploadClient(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.TryAddInfrastructure();

            services.TryAddSingleton<MqttUploadClient>();
            services.TryAddSingleton<IMqttUploadClient>(provider => provider.GetRequiredService<MqttUploadClient>());
            return services;
        }

        /// <summary>
        /// 补注册日志、配置与磁盘缓存服务的默认实现，使本项目在未显式注册时也能独立运行。
        /// 已注册时不覆盖。
        /// </summary>
        private static void TryAddInfrastructure(this IServiceCollection services)
        {
            services.TryAddSingleton<IAppLogger>(_ => new SerilogAppLogger());
            services.TryAddSingleton<IConfigManager>(_ => ConfigManager.Instance);
            services.TryAddSingleton<IDiskCacheService>(_ =>
            {
                // MQTT 待上传缓存是临时数据，统一放 {app}\Temp 下，避免污染程序根目录；卸载时整目录清理
                string cacheDir = Path.Combine(AppPathPlaceholder.TempRootDirectory, "MqttCache");
                return new DiskCacheService(cacheDir);
            });
        }
    }
}
