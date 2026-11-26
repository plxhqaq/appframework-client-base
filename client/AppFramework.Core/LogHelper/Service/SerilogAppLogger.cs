using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using Serilog;
using Serilog.Events;
using SerilogILogger = Serilog.ILogger;
using SerilogLogger = Serilog.Core.Logger;

namespace AppFramework.Core.LogHelper.Service
{
    /// <summary>
    /// 基于 Serilog 的日志实现：滚动文件输出（按时间 + 按大小），可选控制台输出，
    /// 同时维护内存日志条目供界面查看与导出。
    /// </summary>
    public sealed class SerilogAppLogger : IAppLogger
    {
        /// <summary>
        /// 固定消息模板，避免日志内容中的花括号被 Serilog 当作占位符解析
        /// </summary>
        private const string MessageTemplate = "{Message}";

        private const string SourceContextPropertyName = "SourceContext";

        /// <summary>
        /// 分类属性名。必须与 <see cref="LogOptions.DefaultOutputTemplate"/> 中的 <c>{Category}</c> 一致，
        /// 也是历史日志解析器区分「来源」与「分类」两段的依据。
        /// </summary>
        internal const string CategoryPropertyName = "Category";

        private readonly LogOptions _options;
        private readonly LogEntryBuffer _buffer;
        private readonly SerilogLogger _serilogLogger;
        private bool _disposed;

        /// <summary>
        /// 使用默认选项创建日志实例，日志写入 {程序运行目录}\Log
        /// </summary>
        public SerilogAppLogger() : this(new LogOptions())
        {
        }

        /// <summary>
        /// 使用指定选项创建日志实例
        /// </summary>
        public SerilogAppLogger(LogOptions options)
        {
            _options = options ?? new LogOptions();
            _buffer = new LogEntryBuffer(_options.MaxLogEntries);
            _buffer.EntryAdded += OnBufferEntryAdded;
            _buffer.EntryCleared += OnBufferEntryCleared;
            _serilogLogger = CreateSerilogLogger(_options);
        }

        /// <inheritdoc />
        public int MaxLogEntries
        {
            get => _buffer.MaxEntries;
            set => _buffer.MaxEntries = value;
        }

        /// <inheritdoc />
        public event EventHandler<LogEntry>? LogEntryAdded;

        /// <inheritdoc />
        public event EventHandler? LogEntryCleared;

        /// <inheritdoc />
        public void Log(LogLevel level, string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System)
        {
            message ??= string.Empty;
            source ??= string.Empty;

            if (!_disposed)
            {
                LogEventLevel serilogLevel = ToSerilogLevel(level);
                // 分类与来源都作为结构化属性写入：分类进模板的 [分类] 段，来源进 [来源] 段
                SerilogILogger target = _serilogLogger
                    .ForContext(SourceContextPropertyName, source)
                    .ForContext(CategoryPropertyName, LogCategoryText.ToToken(category));
                target.Write(serilogLevel, exception, MessageTemplate, message);
            }

            // 内存日志不受 MinimumLevel 限制，保证界面能看到全部调用
            _buffer.Add(new LogEntry
            {
                Time = DateTime.Now,
                Level = level,
                Category = category,
                Message = message,
                Source = source,
                Exception = exception,
                ExceptionText = exception?.ToString() ?? string.Empty,
                ThreadId = Environment.CurrentManagedThreadId
            });
        }

        /// <inheritdoc />
        public void Verbose(string message, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Verbose, message, null, source, category);

        /// <inheritdoc />
        public void Debug(string message, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Debug, message, null, source, category);

        /// <inheritdoc />
        public void Info(string message, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Information, message, null, source, category);

        /// <inheritdoc />
        public void Warn(string message, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Warning, message, null, source, category);

        /// <inheritdoc />
        public void Error(string message, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Error, message, null, source, category);

        /// <inheritdoc />
        public void Error(string message, Exception? exception, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Error, message, exception, source, category);

        /// <inheritdoc />
        public void Error(Exception exception, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Error, exception?.Message ?? string.Empty, exception, source, category);

        /// <inheritdoc />
        public void Fatal(string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System)
            => Log(LogLevel.Fatal, message, exception, source, category);

        /// <inheritdoc />
        public bool IsEnabled(LogLevel level)
        {
            return !_disposed && _serilogLogger.IsEnabled(ToSerilogLevel(level));
        }

        /// <inheritdoc />
        public IReadOnlyList<LogEntry> GetLogEntries() => _buffer.Snapshot();

        /// <inheritdoc />
        public void ClearLogs() => _buffer.Clear();

        /// <inheritdoc />
        public async Task<bool> ExportLogsAsync(string filePath, LogExportFormat format = LogExportFormat.Text)
        {
            try
            {
                IReadOnlyList<LogEntry> entries = _buffer.Snapshot();
                string? directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string content = format == LogExportFormat.Csv ? LogEntryFormatter.BuildCsv(entries) : LogEntryFormatter.BuildText(entries);
                await File.WriteAllTextAsync(filePath, content, Encoding.UTF8).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                Error(string.Format(LanguageManager.Instance["LOG_ExportLogFailed"], ex.Message), ex, nameof(SerilogAppLogger));
                return false;
            }
        }

        /// <summary>
        /// 关闭并刷新日志管道，释放后不再写入文件
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _buffer.EntryAdded -= OnBufferEntryAdded;
            _buffer.EntryCleared -= OnBufferEntryCleared;
            _serilogLogger.Dispose();
        }

        private void OnBufferEntryCleared(object? sender, EventArgs e)
        {
            LogEntryCleared?.Invoke(sender, e);
        }

        private void OnBufferEntryAdded(object? sender, LogEntry entry)
        {
            LogEntryAdded?.Invoke(this, entry);
        }

        private static SerilogLogger CreateSerilogLogger(LogOptions options)
        {
            string directory = options.ResolveDirectory();
            Directory.CreateDirectory(directory);

            LoggerConfiguration configuration = new LoggerConfiguration()
                .MinimumLevel.Is(ToSerilogLevel(options.MinimumLevel))
                .Enrich.WithThreadId()
                .WriteTo.File(
                    path: options.ResolveFilePath(),
                    outputTemplate: options.OutputTemplate,
                    encoding: options.Encoding,
                    rollingInterval: ToSerilogRollingInterval(options.RollingInterval),
                    rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: options.FileSizeLimitBytes,
                    retainedFileCountLimit: options.RetainedFileCountLimit);

            if (options.WriteToConsole)
            {
                configuration = configuration.WriteTo.Console(outputTemplate: options.OutputTemplate);
            }

            return configuration.CreateLogger();
        }

        private static LogEventLevel ToSerilogLevel(LogLevel level)
        {
            return level switch
            {
                LogLevel.Verbose => LogEventLevel.Verbose,
                LogLevel.Debug => LogEventLevel.Debug,
                LogLevel.Information => LogEventLevel.Information,
                LogLevel.Warning => LogEventLevel.Warning,
                LogLevel.Error => LogEventLevel.Error,
                LogLevel.Fatal => LogEventLevel.Fatal,
                _ => LogEventLevel.Information
            };
        }

        private static RollingInterval ToSerilogRollingInterval(LogRollingInterval interval)
        {
            return interval switch
            {
                LogRollingInterval.Infinite => RollingInterval.Infinite,
                LogRollingInterval.Year => RollingInterval.Year,
                LogRollingInterval.Month => RollingInterval.Month,
                LogRollingInterval.Day => RollingInterval.Day,
                LogRollingInterval.Hour => RollingInterval.Hour,
                LogRollingInterval.Minute => RollingInterval.Minute,
                _ => RollingInterval.Day
            };
        }
    }
}
