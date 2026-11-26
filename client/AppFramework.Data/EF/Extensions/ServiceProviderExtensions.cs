using AppFramework.Data.EF.Initialization;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Data.EF.Extensions
{
    /// <summary>
    /// 数据库初始化扩展方法
    /// </summary>
    public static class ServiceProviderExtensions
    {
        /// <summary>
        /// 显式初始化两个库（系统库 → 历史库）。初始化是幂等的，
        /// 未显式调用时也会在第一次创建工作单元时自动执行。
        /// 建议在应用启动阶段、主窗口创建之前调用，使数据库问题尽早暴露并留下日志。
        /// </summary>
        /// <param name="provider">服务提供者</param>
        public static void InitializeDatabase(this IServiceProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);
            provider.GetRequiredService<IAppDatabaseBootstrapper>().Initialize();
        }

        /// <summary>
        /// <see cref="InitializeDatabase"/> 的异步版本
        /// </summary>
        /// <param name="provider">服务提供者</param>
        /// <param name="cancellationToken">取消令牌</param>
        public static Task InitializeDatabaseAsync(this IServiceProvider provider, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(provider);
            return provider.GetRequiredService<IAppDatabaseBootstrapper>().InitializeAsync(cancellationToken);
        }
    }
}
