using AppFramework.Communication.WebApi.DataSend;
using AppFramework.Communication.WebApi.IoT;
using AppFramework.Communication.WebApi.Mes;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Service;
using AppFramework.Core.Utils;
using AppFramework.Service.Cache;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Communication.WebApi.Extensions
{
    /// <summary>
    /// 应用层网络接口的注册扩展方法。
    /// 四组接口（MES / MES 中转站 / 数采 / IoT）相互独立，可整体注册，也可按需单独注册。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 一次性注册 MES、MES 中转站、数采、IoT 四组接口客户端。
        /// 建议先调用 AddAppLogger 与 AddConfigManager 注册日志与配置服务；
        /// 若未注册，此处会补上默认实现以保证可独立运行。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddApplicationWebApi(this IServiceCollection services)
        {
            services.AddMesApiClient();
            services.AddMesRelayApiClient();
            services.AddDataSendApiClient();
            services.AddIoTApiClient();
            return services;
        }

        /// <summary>
        /// 注册 MES 接口客户端。返回 <see cref="IHttpClientBuilder"/>，
        /// 便于按需继续追加重试、熔断等处理程序。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IHttpClientBuilder AddMesApiClient(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.TryAddInfrastructure();

            IHttpClientBuilder builder = services.AddHttpClient<MesApiClient>(ConfigureHttpClient);
            services.AddTransient<IMesApiClient>(provider => provider.GetRequiredService<MesApiClient>());
            return builder;
        }

        /// <summary>注册 MES UploadData 接口客户端（无 Token、按模块独立 Base URL）。</summary>
        public static IHttpClientBuilder AddMesRelayApiClient(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.TryAddInfrastructure();

            IHttpClientBuilder builder = services.AddHttpClient<MesRelayApiClient>(ConfigureHttpClient);
            services.AddTransient<IMesRelayApiClient>(provider => provider.GetRequiredService<MesRelayApiClient>());
            return builder;
        }

        /// <summary>
        /// 注册数采接口客户端。返回 <see cref="IHttpClientBuilder"/>，
        /// 便于按需继续追加重试、熔断等处理程序。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IHttpClientBuilder AddDataSendApiClient(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.TryAddInfrastructure();

            IHttpClientBuilder builder = services.AddHttpClient<DataSendApiClient>(ConfigureHttpClient);
            services.AddTransient<IDataSendApiClient>(provider => provider.GetRequiredService<DataSendApiClient>());
            return builder;
        }

        /// <summary>
        /// 注册 IoT 接口客户端。返回 <see cref="IHttpClientBuilder"/>，
        /// 便于按需继续追加重试、熔断等处理程序。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IHttpClientBuilder AddIoTApiClient(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.TryAddInfrastructure();

            IHttpClientBuilder builder = services.AddHttpClient<IoTApiClient>(ConfigureHttpClient);
            services.AddTransient<IIoTApiClient>(provider => provider.GetRequiredService<IoTApiClient>());
            return builder;
        }

        /// <summary>
        /// 超时由各接口配置文件的 TimeoutSeconds 逐次控制，
        /// 因此取消 HttpClient 自身的整体超时上限，避免两者互相干扰。
        /// </summary>
        private static void ConfigureHttpClient(HttpClient httpClient)
        {
            httpClient.Timeout = Timeout.InfiniteTimeSpan;
        }

        /// <summary>
        /// 补注册日志与配置服务的默认实现，使本项目在未显式注册时也能独立运行。
        /// 已注册时不覆盖。
        /// </summary>
        private static void TryAddInfrastructure(this IServiceCollection services)
        {
            services.TryAddSingleton<IAppLogger>(_ => new SerilogAppLogger());
            services.TryAddSingleton<IConfigManager>(_ => ConfigManager.Instance);
            services.TryAddSingleton<IDiskCacheService>(_ =>
            {
                // 接口缓存是临时数据，统一放 {app}\Temp 下，避免污染程序根目录；卸载时整目录清理
                string cacheDir = Path.Combine(AppPathPlaceholder.TempRootDirectory, "ApiCache");
                return new DiskCacheService(cacheDir);
            });
        }
    }
}
