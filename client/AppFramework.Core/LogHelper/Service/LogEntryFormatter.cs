using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Service
{
    /// <summary>
    /// 日志条目文本化：内存日志导出（<see cref="SerilogAppLogger.ExportLogsAsync"/>）与
    /// 历史日志查询结果导出（历史日志窗口）共用同一份格式，避免两处各写一套列。
    /// 列顺序：时间 / 级别 / 分类 / 来源 / 内容 / 异常。
    /// </summary>
    public static class LogEntryFormatter
    {
        /// <summary>
        /// 纯文本格式：每条一行摘要，来源、异常各占一行缩进
        /// </summary>
        public static string BuildText(IReadOnlyList<LogEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);

            StringBuilder builder = new();
            builder.AppendLine(string.Format(LanguageManager.Instance["LOG_ExportTime"], DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            builder.AppendLine(string.Format(LanguageManager.Instance["LOG_TotalEntries"], entries.Count));
            builder.AppendLine(new string('=', 50));
            builder.AppendLine();

            foreach (LogEntry entry in entries)
            {
                builder.AppendLine($"[{entry.Time:yyyy-MM-dd HH:mm:ss}] [{entry.LevelText}] [{entry.CategoryToken}] {entry.Message}");
                if (!string.IsNullOrEmpty(entry.Source))
                {
                    builder.AppendLine(string.Format(LanguageManager.Instance["LOG_Source"], entry.Source));
                }
                if (!string.IsNullOrEmpty(entry.ExceptionText))
                {
                    builder.AppendLine(string.Format(LanguageManager.Instance["LOG_Exception"], entry.ExceptionText));
                }
                builder.AppendLine();
            }
            return builder.ToString();
        }

        /// <summary>
        /// CSV 格式：首行取本地化表头
        /// </summary>
        public static string BuildCsv(IReadOnlyList<LogEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);

            StringBuilder builder = new();
            builder.AppendLine(LanguageManager.Instance["LOG_CsvHeader"]);

            foreach (LogEntry entry in entries)
            {
                builder.AppendLine(string.Join(',',
                    EscapeCsvField(entry.Time.ToString("yyyy-MM-dd HH:mm:ss")),
                    EscapeCsvField(entry.LevelText),
                    EscapeCsvField(entry.CategoryToken),
                    EscapeCsvField(entry.Source),
                    EscapeCsvField(entry.Message),
                    EscapeCsvField(entry.ExceptionText)));
            }
            return builder.ToString();
        }

        private static string EscapeCsvField(string field)
        {
            if (string.IsNullOrEmpty(field))
            {
                return string.Empty;
            }
            // 含分隔符、引号或换行时需要用引号包裹，并把内部引号双写
            if (field.Contains(',') || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
            {
                return $"\"{field.Replace("\"", "\"\"")}\"";
            }
            return field;
        }
    }
}
