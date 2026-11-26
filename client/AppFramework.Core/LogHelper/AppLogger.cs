using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.LogHelper.Service;

namespace AppFramework.Core.LogHelper
{
    /// <summary>
    /// 静态日志门面，便于在非依赖注入场景（静态类、全局异常处理器、启动早期）直接调用。
    /// 初始化之前产生的日志会先缓存，待 <see cref="Initialize(IAppLogger)"/> 之后按原级别补写，
    /// 因此可以在容器构建完成之前就开始记录日志。
    /// </summary>
    public static class AppLogger
    {
        /// <summary>
        /// 初始化前最多缓存的日志条数，超出后丢弃最旧的一条
        /// </summary>
        private const int MaxPendingLogs = 1000;

        private static readonly object SyncRoot = new();
        private static readonly Queue<PendingLog> PendingLogs = new();

        private static IAppLogger? _instance;

        /// <summary>
        /// 当前日志实例，未初始化时为 null
        /// </summary>
        public static IAppLogger? Current
        {
            get
            {
                lock (SyncRoot)
                {
                    return _instance;
                }
            }
        }

        /// <summary>
        /// 是否已完成初始化
        /// </summary>
        public static bool IsInitialized => Current is not null;

        /// <summary>
        /// 使用外部创建的日志实例初始化静态门面，并补写初始化前缓存的日志。
        /// 依赖注入场景由 AddAppLogger 扩展方法自动调用，通常无需手动调用。
        /// </summary>
        public static void Initialize(IAppLogger logger)
        {
            ArgumentNullException.ThrowIfNull(logger);

            List<PendingLog> pending;
            lock (SyncRoot)
            {
                _instance = logger;
                pending = [.. PendingLogs];
                PendingLogs.Clear();
            }

            foreach (PendingLog log in pending)
            {
                logger.Log(log.Level, log.Message, log.Exception, log.Source, log.Category);
            }
        }

        /// <summary>
        /// 直接按选项创建默认的 Serilog 实现并完成初始化，返回实例以便注册到容器。
        /// 适用于不使用依赖注入的场景。
        /// </summary>
        public static IAppLogger Initialize(Action<LogOptions>? configure = null)
        {
            LogOptions options = new();
            configure?.Invoke(options);
            SerilogAppLogger logger = new(options);
            Initialize(logger);
            return logger;
        }

        /// <summary>
        /// 写入详细跟踪日志
        /// </summary>
        public static void Verbose(string message, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Verbose, message, null, source, category);

        /// <summary>
        /// 写入调试日志
        /// </summary>
        public static void Debug(string message, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Debug, message, null, source, category);

        /// <summary>
        /// 写入常规信息日志
        /// </summary>
        public static void Info(string message, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Information, message, null, source, category);

        /// <summary>
        /// 写入警告日志
        /// </summary>
        public static void Warn(string message, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Warning, message, null, source, category);

        /// <summary>
        /// 写入错误日志
        /// </summary>
        public static void Error(string message, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Error, message, null, source, category);

        /// <summary>
        /// 写入带异常的错误日志。异常可为空，此时等价于只记录消息。
        /// </summary>
        public static void Error(string message, Exception? exception, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Error, message, exception, source, category);

        /// <summary>
        /// 写入异常错误日志，日志内容取异常消息
        /// </summary>
        public static void Error(Exception exception, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Error, exception?.Message ?? string.Empty, exception, source, category);

        /// <summary>
        /// 写入致命错误日志
        /// </summary>
        public static void Fatal(string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System)
            => Write(LogLevel.Fatal, message, exception, source, category);

        /// <summary>
        /// 按指定级别写入日志
        /// </summary>
        public static void Log(LogLevel level, string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System)
            => Write(level, message, exception, source, category);

        /// <summary>
        /// 释放并刷新日志管道。应用退出时调用；由容器托管时容器释放会自动处理。
        /// 调用后静态门面回到未初始化状态，后续日志会重新进入缓存队列。
        /// </summary>
        public static void CloseAndFlush()
        {
            IAppLogger? logger;
            lock (SyncRoot)
            {
                logger = _instance;
                _instance = null;
            }
            logger?.Dispose();
        }

        private static void Write(LogLevel level, string message, Exception? exception, string source, LogCategory category)
        {
            IAppLogger? logger;
            lock (SyncRoot)
            {
                logger = _instance;
                if (logger is null)
                {
                    if (PendingLogs.Count >= MaxPendingLogs)
                    {
                        PendingLogs.Dequeue();
                    }
                    PendingLogs.Enqueue(new PendingLog(level, message, exception, source, category));
                    return;
                }
            }
            // 在锁外执行写入，避免日志 IO 阻塞其他线程
            logger.Log(level, message, exception, source, category);
        }

        private sealed record PendingLog(LogLevel Level, string Message, Exception? Exception, string Source, LogCategory Category);
    }
}
