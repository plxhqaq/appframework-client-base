using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Service.Maintenance.Extensions
{
    /// <summary>
    /// 数据维护服务注册扩展方法
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册数据维护服务（单例）：数据库容量与目录用量统计、旧文件清理、数据库压缩。
        /// 依赖配置管理（<see cref="AppFramework.Core.Config.Service.IConfigManager"/>）与
        /// 工作单元工厂（<see cref="AppFramework.Data.Abstractions.IUnitOfWorkFactory"/>），
        /// 需先注册这两项基础设施
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddDataMaintenance(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<IDataMaintenanceService, DataMaintenanceService>();
            services.TryAddSingleton<DiskMonitorService>();
            services.TryAddSingleton<HistoryCleanupService>();
            return services;
        }
    }
}
