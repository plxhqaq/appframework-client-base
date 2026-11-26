using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Service.Documents.Extensions
{
    /// <summary>
    /// 客户端文档服务注册扩展方法（ST-14）。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册文档本地副本与增量同步服务、自动同步触发器（均单例）。
        /// 依赖 <see cref="Communication.Server.DocumentClient"/> 与 <see cref="Communication.Server.IServerGateway"/>
        /// （由服务器连接层的 AddServerGateway 先行注册）及配置管理
        /// （<see cref="AppFramework.Core.Config.Service.IConfigManager"/>，用于定位配置目录下的 ClientDocs/）。
        /// 注意：DocumentSyncService 构造即把内置种子文档释放到配置目录（磁盘 IO + 哈希），
        /// 组合根宜在后台解析它，别放在启动主线程上。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddClientDocuments(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<DocumentSyncService>();
            services.TryAddSingleton<DocumentAutoSyncService>();
            return services;
        }
    }
}
