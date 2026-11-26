using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;

namespace AppFramework.Service.Login.OperationLog;

/// <summary>
/// 操作日志本地落盘实现（ST-15 / C3）：埋点经有界队列异步写入按天滚动的 jsonl，
/// 落在配置目录下的 <c>OperationLogs/</c>（与 <see cref="AppLogger"/> 分开，语义独立、便于后续服务端归档）。
/// <para>
/// 设计约束（对齐任务 §6/§7）：<br/>
/// 1) 埋点绝不阻塞 UI/业务线程——<see cref="Log"/> 只做 <c>TryAdd</c>，满了就丢弃并记一条 AppLogger（不抛）。<br/>
/// 2) 落盘失败（磁盘满/只读）只影响这一条审计，主流程无感。<br/>
/// 3) 在线上报为后续可选项：服务端 <c>POST /api/operation-logs</c> 端点尚未定义，此处先本地兜底，
///    未来加一层“离线暂存 / 重连补传”队列即可，不改埋点侧契约。
/// </para>
/// </summary>
public sealed class OperationLogService : IOperationLogService, IDisposable
{
    private const string LogSource = "OperationLog";
    private const string DirectoryName = "OperationLogs";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SysSharedResources _sharedResources;
    private readonly BlockingCollection<OperationRecord> _queue = new(new ConcurrentQueue<OperationRecord>(), 8192);
    private readonly Thread _writer;
    private readonly CancellationTokenSource _stop = new();

    private string _currentDayKey = string.Empty;

    public OperationLogService(SysSharedResources sharedResources)
    {
        _sharedResources = sharedResources;
        _writer = new Thread(WriteLoop)
        {
            Name = "OperationLogWriter",
            IsBackground = true,
        };
        _writer.Start();
    }

    /// <inheritdoc/>
    public void Log(OperationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            // 有界队列 + 零等待：审计埋点不能反过来拖垮业务，宁可丢一条记录并留痕，也不阻塞调用线程
            if (!_queue.TryAdd(record))
            {
                AppLogger.Warn($"操作日志队列已满，丢弃一条记录：{record.Action}/{record.Target}", LogSource, category: LogCategory.Data);
            }
        }
        catch (InvalidOperationException)
        {
            // 进程退出中队列已 CompleteAdding：忽略，退出期不再接受新审计
        }
        catch (Exception ex)
        {
            AppLogger.Error($"操作日志入队失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
        }
    }

    /// <inheritdoc/>
    public void LogAction(OperationAction action, string target, string? detail = null, bool success = true, string? error = null)
    {
        try
        {
            var user = _sharedResources.NowLoginUser;
            Log(new OperationRecord(
                DateTimeOffset.UtcNow,
                user?.UserName ?? string.Empty,
                user?.SysRole?.RoleName ?? string.Empty,
                _sharedResources.IsEphemeralLogin,
                action,
                target ?? string.Empty,
                detail,
                success,
                error));
        }
        catch (Exception ex)
        {
            // 构造记录本身也不得影响主流程
            AppLogger.Error($"构造操作日志记录失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
        }
    }

    private void WriteLoop()
    {
        try
        {
            foreach (OperationRecord record in _queue.GetConsumingEnumerable(_stop.Token))
            {
                TryAppend(record);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            AppLogger.Error($"操作日志写线程异常退出：{ex.Message}", ex, LogSource, category: LogCategory.Data);
        }
        finally
        {
            // 退出前尽量把已入队未落盘的排干（有界等待，避免卡进程退出）
            DrainRemaining();
        }
    }

    private void DrainRemaining()
    {
        try
        {
            while (_queue.TryTake(out OperationRecord record, TimeSpan.FromMilliseconds(50)))
            {
                TryAppend(record);
            }
        }
        catch
        {
            // 退出期尽力而为
        }
    }

    private void TryAppend(OperationRecord record)
    {
        try
        {
            string baseDir = ConfigManager.Instance.BaseDirectory;
            string dir = Path.Combine(baseDir, DirectoryName);
            Directory.CreateDirectory(dir);

            string dayKey = DateTime.Now.ToString("yyyy-MM-dd");
            if (!string.Equals(dayKey, _currentDayKey, StringComparison.Ordinal))
            {
                _currentDayKey = dayKey;
                TryPruneOldFiles(dir);
            }

            string line = JsonSerializer.Serialize(record, Json);
            File.AppendAllText(Path.Combine(dir, $"{dayKey}.jsonl"), line + Environment.NewLine);
        }
        catch (Exception ex)
        {
            // 磁盘满/只读/路径异常：只记 AppLogger，绝不让审计落盘失败冒泡到业务
            AppLogger.Error($"操作日志落盘失败：{ex.Message}", ex, LogSource, category: LogCategory.Data);
        }
    }

    private void TryPruneOldFiles(string dir)
    {
        try
        {
            // C6: 从配置读取留存天数，0 = 永不自动删除
            int retentionDays = ConfigManager.Instance.Get<SoftwareSettings>().OperationLogRetentionDays;
            if (retentionDays <= 0)
            {
                return;
            }

            DateTimeOffset cutoff = DateTimeOffset.Now.AddDays(-retentionDays);
            foreach (string file in Directory.GetFiles(dir, "*.jsonl"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff.UtcDateTime)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"操作日志留存清理失败（忽略）：{ex.Message}", LogSource, category: LogCategory.Data);
        }
    }

    public void Dispose()
    {
        try
        {
            _queue.CompleteAdding();
            _stop.Cancel();
            _writer.Join(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // 退出期忽略
        }
        finally
        {
            _queue.Dispose();
            _stop.Dispose();
        }
    }
}
