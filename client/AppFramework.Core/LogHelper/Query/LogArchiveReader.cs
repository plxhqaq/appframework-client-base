using System.Diagnostics;
using System.Text;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Query
{
    /// <summary>
    /// 历史日志读取实现：按 <c>{日志根}\{yyyy}\{MM}\Log*.txt</c> 枚举，只打开时间区间覆盖的月份，
    /// 流式逐行解析，命中上限或越过结束时间即停。
    /// <para>
    /// 只读不写：以 <see cref="FileShare.ReadWrite"/> 打开，允许与正在写入的 Serilog 文件句柄共存。
    /// </para>
    /// </summary>
    public sealed class LogArchiveReader : ILogArchiveReader
    {
        private const string FileSearchPattern = "Log*.txt";

        private readonly string? _directory;

        /// <summary>
        /// 使用默认日志目录（{应用根}\Data\Logs）创建读取器
        /// </summary>
        public LogArchiveReader()
        {
        }

        /// <summary>
        /// 使用指定日志根目录创建读取器，供单元测试注入临时目录
        /// </summary>
        public LogArchiveReader(string directory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory);
            _directory = Path.GetFullPath(directory);
        }

        /// <inheritdoc />
        public string LogRootDirectory => _directory ?? new LogOptions().ResolveDirectory();

        /// <inheritdoc />
        public async Task<LogQueryResult> QueryAsync(LogQueryFilter filter, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(filter);

            Stopwatch stopwatch = Stopwatch.StartNew();
            string root = LogRootDirectory;
            if (!Directory.Exists(root))
            {
                stopwatch.Stop();
                return LogQueryResult.Empty(stopwatch.Elapsed);
            }

            DateTime start = filter.Start <= filter.End ? filter.Start : filter.End;
            DateTime end = filter.Start <= filter.End ? filter.End : filter.Start;

            List<LogEntry> entries = [];
            int totalScanned = 0;
            int filesScanned = 0;
            int errorCount = 0;
            int warningCount = 0;
            bool truncated = false;

            // 命中即入列并累计统计；返回 true 表示已达上限，需要停止扫描
            bool Collect(LogEntry entry)
            {
                if (!filter.Matches(entry))
                {
                    return false;
                }

                if (entry.Level is LogLevel.Error or LogLevel.Fatal)
                {
                    errorCount++;
                }
                else if (entry.Level == LogLevel.Warning)
                {
                    warningCount++;
                }

                entries.Add(entry);
                if (entries.Count >= filter.EffectiveMaxEntries)
                {
                    truncated = true;
                    return true;
                }
                return false;
            }

            foreach (string file in EnumerateFiles(root, start, end))
            {
                cancellationToken.ThrowIfCancellationRequested();
                filesScanned++;

                bool stop;
                try
                {
                    (stop, int scanned) = await ScanFileAsync(file, filter, Collect, cancellationToken).ConfigureAwait(false);
                    totalScanned += scanned;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // 单个文件读不了不影响其它文件：记一条警告后继续
                    AppLogger.Warn($"读取日志文件失败：{Path.GetFileName(file)}（{ex.Message}）", nameof(LogArchiveReader), category: LogCategory.System);
                    continue;
                }

                if (truncated || stop)
                {
                    break;
                }
            }

            stopwatch.Stop();
            return new LogQueryResult
            {
                Entries = entries,
                TotalScanned = totalScanned,
                FilesScanned = filesScanned,
                Truncated = truncated,
                Elapsed = stopwatch.Elapsed,
                ErrorCount = errorCount,
                WarningCount = warningCount
            };
        }

        /// <summary>
        /// 逐月枚举 <c>{root}\{yyyy}\{MM}</c> 下按文件名升序（即时间升序）的日志文件
        /// </summary>
        private static IEnumerable<string> EnumerateFiles(string root, DateTime start, DateTime end)
        {
            DateTime cursor = new(start.Year, start.Month, 1);
            DateTime last = new(end.Year, end.Month, 1);
            while (cursor <= last)
            {
                string monthDirectory = Path.Combine(root, cursor.ToString("yyyy"), cursor.ToString("MM"));
                if (Directory.Exists(monthDirectory))
                {
                    foreach (string file in Directory
                                 .EnumerateFiles(monthDirectory, FileSearchPattern)
                                 .OrderBy(static path => path, StringComparer.Ordinal))
                    {
                        yield return file;
                    }
                }
                cursor = cursor.AddMonths(1);
            }
        }

        /// <summary>
        /// 扫描单个文件：命中头行即移交上一条（连同其异常续行），越过结束时间即停。
        /// 返回「是否应停止整体扫描」与本文件解析到的条数。
        /// </summary>
        private static async Task<(bool Stop, int Scanned)> ScanFileAsync(
            string file,
            LogQueryFilter filter,
            Func<LogEntry, bool> collect,
            CancellationToken cancellationToken)
        {
            int scanned = 0;
            LogEntry? pending = null;

            await using (FileStream stream = new(
                             file,
                             FileMode.Open,
                             FileAccess.Read,
                             FileShare.ReadWrite | FileShare.Delete,
                             bufferSize: 64 * 1024,
                             useAsync: true))
            using (StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                while (true)
                {
                    string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    if (LogFileParser.TryParse(line, out LogEntry? parsed) && parsed is not null)
                    {
                        scanned++;
                        bool stop = pending is not null && collect(pending);
                        pending = parsed;

                        // 文件内时间单调递增：越过结束时间后剩余行必然也越界
                        if (parsed.Time > filter.End)
                        {
                            stop = true;
                        }

                        if (stop)
                        {
                            return (true, scanned);
                        }
                    }
                    else if (pending is not null)
                    {
                        LogFileParser.AppendContinuation(pending, line);
                    }
                }
            }

            // 文件末尾的最后一条
            return (pending is not null && collect(pending), scanned);
        }
    }
}
