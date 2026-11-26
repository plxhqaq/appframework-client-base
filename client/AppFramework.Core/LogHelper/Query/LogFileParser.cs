using System.Globalization;
using System.Text.RegularExpressions;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Query
{
    /// <summary>
    /// 日志文件单行解析器。与 <see cref="LogOptions.DefaultOutputTemplate"/> 构成格式契约：
    /// 改模板必须同步改这里与 <c>LogFileParserTests</c>。
    /// <para>
    /// 兼容面：
    /// 1. 线程段新写法 <c>[T:n]</c> 与旧写法 <c>[ThreadID:n]</c>；
    /// 2. 级别三字码 <c>INF/WRN/ERR</c> 与旧文件里实际输出的全称 <c>Information/Warning</c>；
    /// 3. 分类段缺失（旧文件）时回退 <see cref="LogCategory.System"/>；
    /// 4. 不匹配且非空的行视为上一条的异常续行，追加到 <see cref="LogEntry.ExceptionText"/>。
    /// </para>
    /// </summary>
    internal static class LogFileParser
    {
        /// <summary>
        /// 行格式：时间 [T:线程] [来源] [分类?] 级别 - 内容
        /// 正则自右向左判定，因此旧格式（无分类段）天然命中 <c>cat</c> 组缺省分支。
        /// </summary>
        private const string LinePattern =
            @"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},\d{3})\s+" +
            @"\[(?:ThreadID|T):(?<tid>\d+)\]\s+" +
            @"\[(?<src>[^\]]*)\]" +
            @"(?:\s+\[(?<cat>[A-Za-z]+)\])?" +
            @"\s+(?<lvl>VRB|DBG|INF|WRN|ERR|FTL|Verbose|Debug|Information|Warning|Error|Fatal)\s+-\s+" +
            @"(?<msg>.*)$";

        private static readonly Regex LineRegex = new(LinePattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// 解析一行。返回 false 表示该行不是日志头行（可能是异常续行或脏行）。
        /// </summary>
        internal static bool TryParse(string? line, out LogEntry? entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                return false;
            }

            Match match = LineRegex.Match(line);
            if (!match.Success)
            {
                return false;
            }

            if (!TryParseTimestamp(match.Groups["ts"].Value, out DateTime time))
            {
                return false;
            }

            string source = match.Groups["src"].Value;
            LogCategory category = LogCategory.System;
            if (match.Groups["cat"].Success)
            {
                string candidate = match.Groups["cat"].Value;
                if (LogCategoryText.IsToken(candidate))
                {
                    category = LogCategoryText.Parse(candidate);
                }
                else
                {
                    // 两个方括号段但第二段不是已知分类：按「来源 补充段」合回来源，避免丢信息
                    source = string.IsNullOrEmpty(source) ? candidate : $"{source} {candidate}";
                }
            }

            entry = new LogEntry
            {
                Time = time,
                Level = ParseLevel(match.Groups["lvl"].Value),
                Category = category,
                Message = match.Groups["msg"].Value,
                Source = source,
                ThreadId = int.TryParse(match.Groups["tid"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int threadId)
                    ? threadId
                    : 0
            };
            return true;
        }

        /// <summary>
        /// 把一行续行原文追加到条目的异常文本
        /// </summary>
        internal static void AppendContinuation(LogEntry entry, string line)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            string text = line.TrimEnd();
            entry.ExceptionText = string.IsNullOrEmpty(entry.ExceptionText)
                ? text
                : entry.ExceptionText + Environment.NewLine + text;
        }

        private static bool TryParseTimestamp(string text, out DateTime time)
        {
            // 毫秒分隔符是逗号，换成点再按固定格式解析，避免依赖地域设置
            return DateTime.TryParseExact(
                text.Replace(',', '.'),
                "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out time);
        }

        private static LogLevel ParseLevel(string text)
        {
            return text switch
            {
                "VRB" or "Verbose" => LogLevel.Verbose,
                "DBG" or "Debug" => LogLevel.Debug,
                "WRN" or "Warning" => LogLevel.Warning,
                "ERR" or "Error" => LogLevel.Error,
                "FTL" or "Fatal" => LogLevel.Fatal,
                _ => LogLevel.Information
            };
        }
    }
}
