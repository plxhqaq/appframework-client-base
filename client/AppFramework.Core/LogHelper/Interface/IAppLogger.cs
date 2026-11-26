using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Interface
{
    /// <summary>
    /// 应用日志接口。业务代码只依赖本接口，不感知底层日志框架（当前实现基于 Serilog）。
    /// 释放实例时会关闭并刷新日志管道，建议在应用退出时释放（由容器托管时会自动释放）。
    /// </summary>
    public interface IAppLogger : IDisposable
    {
        /// <summary>
        /// 内存中保留的日志条目上限，小于等于 0 表示不限制
        /// </summary>
        int MaxLogEntries { get; set; }

        /// <summary>
        /// 新增内存日志条目时触发。可能在任意线程触发，界面绑定需自行切换到 UI 线程。
        /// </summary>
        event EventHandler<LogEntry>? LogEntryAdded;

        /// <summary>
        /// 清空内存日志条目时触发。可能在任意线程触发，界面绑定需自行切换到 UI 线程。
        /// </summary>
        event EventHandler? LogEntryCleared;

        /// <summary>
        /// 按指定级别写入日志
        /// </summary>
        /// <param name="level">日志级别</param>
        /// <param name="message">日志内容</param>
        /// <param name="exception">关联异常，可为空</param>
        /// <param name="source">日志来源（模块 / 类名），可为空</param>
        /// <param name="category">日志分类，默认为系统类</param>
        void Log(LogLevel level, string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入详细跟踪日志
        /// </summary>
        void Verbose(string message, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入调试日志
        /// </summary>
        void Debug(string message, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入常规信息日志
        /// </summary>
        void Info(string message, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入警告日志
        /// </summary>
        void Warn(string message, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入错误日志
        /// </summary>
        void Error(string message, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入带异常的错误日志。异常可为空，此时等价于只记录消息。
        /// </summary>
        void Error(string message, Exception? exception, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入异常错误日志，日志内容取异常消息
        /// </summary>
        void Error(Exception exception, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 写入致命错误日志
        /// </summary>
        void Fatal(string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System);

        /// <summary>
        /// 判断指定级别的日志是否会写入文件
        /// </summary>
        bool IsEnabled(LogLevel level);

        /// <summary>
        /// 获取内存中日志条目的快照（按时间先后排列）
        /// </summary>
        IReadOnlyList<LogEntry> GetLogEntries();

        /// <summary>
        /// 清空内存中的日志条目，不影响已写入文件的日志
        /// </summary>
        void ClearLogs();

        /// <summary>
        /// 将内存中的日志导出到指定文件
        /// </summary>
        /// <param name="filePath">导出文件完整路径</param>
        /// <param name="format">导出格式</param>
        /// <returns>是否导出成功</returns>
        Task<bool> ExportLogsAsync(string filePath, LogExportFormat format = LogExportFormat.Text);
    }
}
