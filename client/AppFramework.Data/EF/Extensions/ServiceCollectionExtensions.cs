using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Service;
using AppFramework.Data.Abstractions;
using AppFramework.Data.EF.Initialization;
using AppFramework.Data.EF.Query;
using AppFramework.Data.EF.Seeding;
using AppFramework.Data.EF.System;
using AppFramework.Data.EF.UnitOfWork;
using AppFramework.Data.Service.Statistics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Data.EF.Extensions
{
    /// <summary>
    /// 数据库层注册扩展方法
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册数据库访问所需的全部服务，<b>两个库各一套</b>：
        /// <list type="bullet">
        /// <item>历史库（<c>{app}\Data\Database\AppDataBase.db</c>）：连接解析、工作单元工厂、初始化器、统计存储；</item>
        /// <item>系统库（<c>%LocalAppData%\AppFramework\System\AppSystem.db</c>）：连接解析、工作单元工厂、初始化器与三个内置播种器。</item>
        /// </list>
        /// 两套服务互不注入：历史库初始化器只认 <see cref="IDatabaseSeeder"/>，系统库初始化器只认
        /// <see cref="ISystemDatabaseSeeder"/>，从注册层面杜绝「把 Sys 播种器跑进历史库」这类串库事故。
        /// 工作单元工厂为单例且线程安全，每次创建工作单元都会新建独立的 DbContext，
        /// 因此可以安全地注入到单例服务中。
        /// 建议先调用 AddAppLogger 与 AddConfigManager；若未注册，此处会补上默认实现以保证可独立运行。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddAppDatabase(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<IAppLogger>(_ => new SerilogAppLogger());
            services.TryAddSingleton<IConfigManager>(_ => ConfigManager.Instance);

            // —— 历史库 ——
            services.TryAddSingleton<DatabaseConnectionResolver>();
            services.TryAddSingleton<IAsyncQueryExecutor, EfAsyncQueryExecutor>();
            services.TryAddSingleton<IDatabaseInitializer, EfDatabaseInitializer>();
            services.TryAddSingleton<IUnitOfWorkFactory, EfUnitOfWorkFactory>();

            // —— 系统库 ——
            services.TryAddSingleton<SystemDatabaseConnectionResolver>();
            services.TryAddSingleton<ISystemDatabaseInitializer, SystemDatabaseInitializer>();
            services.TryAddSingleton<ISystemUnitOfWorkFactory, EfSystemUnitOfWorkFactory>();

            // 双库启动编排：组合根在窗口创建前显式调用（系统库 → 历史库，任一步失败即阻断启动）
            services.TryAddSingleton<IAppDatabaseBootstrapper, AppDatabaseBootstrapper>();

            // F9：统计桶持久化存储（独立计数器 / 日桶 + 历史投影重建），供统计服务解耦历史明细
            services.TryAddSingleton<IStatisticsStore, StatisticsStore>();

            services.AddHistoryDatabaseSeeders();
            services.AddSystemDatabaseSeeders();

            return services;
        }

        /// <summary>
        /// 注册历史库的种子数据播种器。历史库目前没有内置数据需要播种（历史/统计都是用户跑出来的数据），
        /// 保留这个扩展点是为了后续要加「历史库字典表」时不至于再改 AddAppDatabase。
        /// 需要追加自定义播种器时，直接再注册一个 <see cref="IDatabaseSeeder"/> 即可。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddHistoryDatabaseSeeders(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            return services;
        }

        /// <summary>
        /// 注册系统库的种子数据播种器（内置角色 / 内置用户 / 登录设置）。
        /// 只注册为 <see cref="ISystemDatabaseSeeder"/>，因此不会被历史库初始化器的
        /// <c>IEnumerable&lt;IDatabaseSeeder&gt;</c> 取到（Microsoft DI 的集合解析只匹配精确服务类型）。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddSystemDatabaseSeeders(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISystemDatabaseSeeder, SysRoleSeeder>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISystemDatabaseSeeder, SysUserSeeder>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISystemDatabaseSeeder, SysLoginSettingSeeder>());

            return services;
        }
    }
}
