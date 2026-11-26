using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Query
{
    /// <summary>
    /// 历史日志查询结果。除命中条目外带上扫描规模与截断标志，
    /// 界面据此显示「命中 N 条 · 错误 x · 警告 y · 扫描 F 个文件 · 用时 T ms」。
    /// </summary>
    public sealed class LogQueryResult
    {
        /// <summary>
        /// 命中的日志条目（按时间升序）
        /// </summary>
        public IReadOnlyList<LogEntry> Entries { get; init; } = [];

        /// <summary>
        /// 实际解析的日志行数（含未命中过滤条件的行）
        /// </summary>
        public int TotalScanned { get; init; }

        /// <summary>
        /// 实际读取的日志文件数
        /// </summary>
        public int FilesScanned { get; init; }

        /// <summary>
        /// 是否因为达到 <see cref="LogQueryFilter.MaxEntries"/> 而提前结束
        /// </summary>
        public bool Truncated { get; init; }

        /// <summary>
        /// 查询耗时
        /// </summary>
        public TimeSpan Elapsed { get; init; }

        /// <summary>
        /// 命中条目中的错误数（含致命错误）
        /// </summary>
        public int ErrorCount { get; init; }

        /// <summary>
        /// 命中条目中的警告数
        /// </summary>
        public int WarningCount { get; init; }

        /// <summary>
        /// 空结果，用于目录不存在等无内容场景
        /// </summary>
        public static LogQueryResult Empty(TimeSpan elapsed) => new() { Elapsed = elapsed };
    }
}
