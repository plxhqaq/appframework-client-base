using System.Text.Json;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Entity.History;

namespace AppFramework.Service.Persistence.Spool
{
    /// <summary>
    /// 文件 Spool 写入器：将入库失败的数据以 JSON Lines 格式追加写入本地 spool 文件。
    /// 路径约定：%APPROOT%\Spool\pending-{yyyyMMdd}.jsonl（按天分文件避免单文件过大）。
    /// </summary>
    public sealed class FileSpoolWriter : ISpoolWriter
    {
        private const string LogSource = "Spool";
        private readonly SemaphoreSlim _writeGate = new(1, 1);

        /// <inheritdoc />
        public async Task WriteAsync(HistoryRecord record, HistoryRecordData? data, CancellationToken cancellationToken = default)
        {
            try
            {
                SpoolEntry entry = new()
                {
                    SpooledAt = DateTime.Now,
                    RetryCount = 0,
                    Record = record,
                    Data = data,
                };

                string line = JsonSerializer.Serialize(entry);
                string spoolDir = GetSpoolDirectory();
                string filePath = Path.Combine(spoolDir, $"pending-{DateTime.Now:yyyyMMdd}.jsonl");

                await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    Directory.CreateDirectory(spoolDir);
                    await File.AppendAllTextAsync(filePath, line + Environment.NewLine, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _writeGate.Release();
                }

                AppLogger.Warn($"[Spool] 入库失败数据已暂存: {filePath}, SN={record.SerialNumber}", LogSource, category: LogCategory.Data);
            }
            catch (Exception ex)
            {
                // Spool 写入本身失败时仅记日志，绝不影响主测试流程
                AppLogger.Error($"[Spool] 写入 spool 文件失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
            }
        }

        /// <summary>
        /// 获取 Spool 根目录（应用根下 Spool 子目录）。
        /// </summary>
        public static string GetSpoolDirectory()
        {
            return Path.Combine(AppPathPlaceholder.AppRootDirectory, "Spool");
        }

        /// <summary>
        /// 获取已失败（超过重试上限）的归档目录。
        /// </summary>
        public static string GetFailedDirectory()
        {
            return Path.Combine(GetSpoolDirectory(), "failed");
        }
    }
}
