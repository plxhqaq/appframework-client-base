using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.LogHelper.Query;
using AppFramework.Core.LogHelper.Service;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Core.LogHelper.Extensions
{
    /// <summary>
    /// 日志服务注册扩展方法
    /// </summary>
    public static class LogServiceCollectionExtensions
    {
        /// <summary>
        /// 注册基于 Serilog 的日志服务（单例），并初始化 <see cref="AppLogger"/> 静态门面，
        /// 使依赖注入调用与静态方法调用写入同一份日志；同时注册历史日志读取器 <see cref="ILogArchiveReader"/>。
        /// 容器释放时会自动关闭并刷新日志。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <param name="configure">日志选项配置委托，可为空，为空时使用默认选项</param>
        public static IServiceCollection AddAppLogger(this IServiceCollection services, Action<LogOptions>? configure = null)
        {
            return services.AddAppLogger(configure, out _);
        }

        /// <summary>
        /// 注册基于 Serilog 的日志服务，并输出创建的实例，
        /// 便于在容器构建完成之前就使用日志（与 AddConfigCustom 的用法一致）。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <param name="configure">日志选项配置委托，可为空，为空时使用默认选项</param>
        /// <param name="logger">创建的日志实例</param>
        public static IServiceCollection AddAppLogger(
            this IServiceCollection services,
            Action<LogOptions>? configure,
            out IAppLogger logger)
        {
            ArgumentNullException.ThrowIfNull(services);

            LogOptions options = new();
            configure?.Invoke(options);

            SerilogAppLogger instance = new(options);
            services.AddSingleton<IAppLogger>(instance);
            AppLogger.Initialize(instance);

            // 历史日志读取与写入解耦：只读目录、无状态，注册单例供界面与测试共用
            services.AddSingleton<ILogArchiveReader, LogArchiveReader>();

            logger = instance;
            return services;
        }
    }
}
