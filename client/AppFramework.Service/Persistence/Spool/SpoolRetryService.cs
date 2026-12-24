using System.Text.Json;
using AppFramework.Core.IO;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.History;

namespace AppFramework.Service.Persistence.Spool
{
    /// <summary>
    /// Spool 重试后台服务：定时扫描 pending-*.jsonl 文件，逐行反序列化并重试入库。
    /// 成功行从文件中移除；连续失败超过 MaxRetryCount 次的条目移入 failed/ 目录归档。
    /// </summary>
    public sealed class SpoolRetryService
    {
        private const string LogSource = "SpoolRetry";
        private const int MaxRetryCount = 10;
        private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

        private readonly IHistoryRecordService _historyRecordService;
        private CancellationTokenSource? _cts;
        private Task? _loopTask;

        /// <summary>当 spool 中有数据被成功补传时触发（已补传条数）</summary>
        public event EventHandler<int>? EntriesRecovered;

        public SpoolRetryService(IHistoryRecordService historyRecordService)
        {
            _historyRecordService = historyRecordService ?? throw new ArgumentNullException(nameof(historyRecordService));
        }

        /// <summary>
        /// 启动重试循环。
        /// </summary>
        public void Start()
        {
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RetryLoopAsync(_cts.Token));
            AppLogger.Info("Spool 重试服务已启动", LogSource, category: LogCategory.System);
        }

        /// <summary>
        /// 停止重试循环。
        /// </summary>
        public void Stop()
        {
            _cts?.Cancel();
            try { _loopTask?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            _cts?.Dispose();
            _cts = null;
            _loopTask = null;
        }

        private async Task RetryLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    int recovered = await ProcessAllSpoolFilesAsync(token).ConfigureAwait(false);
                    if (recovered > 0)
                    {
                        EntriesRecovered?.Invoke(this, recovered);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Spool 重试轮次异常：{ex.Message}", ex, LogSource, category: LogCategory.Data);
                }

                try
                {
                    await Task.Delay(RetryInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task<int> ProcessAllSpoolFilesAsync(CancellationToken token)
        {
            string spoolDir = FileSpoolWriter.GetSpoolDirectory();
            if (!Directory.Exists(spoolDir))
            {
                return 0;
            }

            string[] files = Directory.GetFiles(spoolDir, "pending-*.jsonl");
            int totalRecovered = 0;

            foreach (string filePath in files)
            {
                token.ThrowIfCancellationRequested();
                int recovered = await ProcessSpoolFileAsync(filePath, token).ConfigureAwait(false);
                totalRecovered += recovered;
            }

            return totalRecovered;
        }

        private async Task<int> ProcessSpoolFileAsync(string filePath, CancellationToken token)
        {
            string[] lines;
            try
            {
                lines = await Task.Run(() => FileIo.ReadAllLines(filePath), token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return 0;
            }

            if (lines.Length == 0)
            {
                // 空文件直接删除
                try { FileIo.Delete(filePath); } catch { }
                return 0;
            }

            List<string> remaining = new();
            int recovered = 0;

            foreach (string line in lines)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                SpoolEntry? entry;
                try
                {
                    entry = JsonSerializer.Deserialize<SpoolEntry>(line);
                }
                catch (JsonException)
                {
                    // 无法解析的行直接归档
                    MoveLineToFailed(line);
                    continue;
                }

                if (entry is null)
                {
                    continue;
                }

                // 尝试入库
                ServiceOperateResult<int> result;
                try
                {
                    result = entry.Data is not null
                        ? await _historyRecordService.InsertHistoryRecordWithDataAsync(entry.Record, entry.Data).ConfigureAwait(false)
                        : Task.Run(() => _historyRecordService.InsertHistoryRecords([entry.Record])).GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                    result = ServiceOperateResult<int>.Failure("入库异常");
                }

                if (result.IsSuccess)
                {
                    recovered++;
                    AppLogger.Info($"Spool 补传成功: SN={entry.Record.SerialNumber}", LogSource, category: LogCategory.Data);
                }
                else
                {
                    entry.RetryCount++;
                    if (entry.RetryCount >= MaxRetryCount)
                    {
                        MoveEntryToFailed(entry);
                    }
                    else
                    {
                        // 更新重试次数后保留在 pending 中
                        remaining.Add(JsonSerializer.Serialize(entry));
                    }
                }
            }

            // 重写 pending 文件（仅保留未成功的条目）
            if (remaining.Count == 0)
            {
                try { FileIo.Delete(filePath); } catch { }
            }
            else
            {
                try
                {
                    string content = string.Join(Environment.NewLine, remaining) + Environment.NewLine;
                    await Task.Run(() => FileIo.WriteAllText(filePath, content), token).ConfigureAwait(false);
                }
                catch (IOException ex)
                {
                    AppLogger.Error($"重写 spool 文件失败: {ex.Message}", ex, LogSource, category: LogCategory.Data);
                }
            }

            return recovered;
        }

        private static void MoveLineToFailed(string line)
        {
            try
            {
                string failedDir = FileSpoolWriter.GetFailedDirectory();
                Directory.CreateDirectory(failedDir);
                string failedFile = Path.Combine(failedDir, $"orphan-{DateTime.Now:yyyyMMddHHmmss}.jsonl");
                FileIo.AppendAllText(failedFile, line + Environment.NewLine);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"归档无法解析行失败: {ex.Message}", ex, LogSource, category: LogCategory.Data);
            }
        }

        private static void MoveEntryToFailed(SpoolEntry entry)
        {
            try
            {
                string failedDir = FileSpoolWriter.GetFailedDirectory();
                Directory.CreateDirectory(failedDir);
                string failedFile = Path.Combine(failedDir, $"dead-{DateTime.Now:yyyyMMdd}.jsonl");
                FileIo.AppendAllText(failedFile, JsonSerializer.Serialize(entry) + Environment.NewLine);
                AppLogger.Warn($"Spool 条目超过最大重试次数({MaxRetryCount})，已归档: SN={entry.Record.SerialNumber}", LogSource, category: LogCategory.Data);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"归档失败条目异常: {ex.Message}", ex, LogSource, category: LogCategory.Data);
            }
        }
    }
}
