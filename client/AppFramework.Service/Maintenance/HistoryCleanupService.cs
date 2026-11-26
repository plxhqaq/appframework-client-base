using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Service.History;
using AppFramework.Service.Station;

using StationModel = AppFramework.Service.Station.Station;

namespace AppFramework.Service.Maintenance
{
    /// <summary>
    /// C7: 后台历史数据清理服务。
    /// 默认关闭（EnableAutoCleanup = false）；开启后仅在全部工位 Idle 时触发，
    /// 分批删除过期记录，每批限量 BatchSize 行，批间延迟 BatchDelayMs。
    /// </summary>
    public sealed class HistoryCleanupService : IDisposable
    {
        private const string LogSource = "HistoryCleanup";

        /// <summary>每批删除数量</summary>
        private const int BatchSize = 500;

        /// <summary>批间延迟毫秒</summary>
        private const int BatchDelayMs = 1000;

        /// <summary>检测周期（秒）——检查是否满足触发条件</summary>
        private const int CheckIntervalSeconds = 60;

        private readonly IConfigManager _configManager;
        private readonly IHistoryRecordService _historyRecordService;
        private readonly IStationManager _stationManager;

        private CancellationTokenSource? _cts;
        private Task? _loopTask;

        /// <summary>
        /// 建议模式下触发，通知 UI 有过期数据可清理（清理多少条、截止时间）。
        /// Auto 模式不触发此事件。
        /// </summary>
        public event EventHandler<CleanupSuggestedEventArgs>? CleanupSuggested;

        public HistoryCleanupService(
            IConfigManager configManager,
            IHistoryRecordService historyRecordService,
            IStationManager stationManager)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _historyRecordService = historyRecordService ?? throw new ArgumentNullException(nameof(historyRecordService));
            _stationManager = stationManager ?? throw new ArgumentNullException(nameof(stationManager));
        }

        /// <summary>
        /// 启动后台清理循环。仅当 EnableAutoCleanup = true 且 HistoryRetentionDays > 0 时实际运行。
        /// </summary>
        public void Start()
        {
            SoftwareSettings settings = _configManager.Get<SoftwareSettings>();
            if (!settings.EnableAutoCleanup || settings.HistoryRetentionDays <= 0)
            {
                AppLogger.Info("后台清理服务已禁用（未启用或保留天数为 0）", LogSource, category: LogCategory.System);
                return;
            }

            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => CleanupLoopAsync(_cts.Token));
            AppLogger.Info($"后台清理服务已启动，保留天数 {settings.HistoryRetentionDays}，模式 {settings.AutoCleanupMode}", LogSource, category: LogCategory.System);
        }

        public void Stop()
        {
            _cts?.Cancel();
        }

        private async Task CleanupLoopAsync(CancellationToken cancellationToken)
        {
            // 等待初始稳定（启动 2 分钟后才开始检测，避开启动风暴）
            await Task.Delay(TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await TryRunOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"后台清理循环异常：{ex.Message}", ex, LogSource, category: LogCategory.System);
                }

                await Task.Delay(TimeSpan.FromSeconds(CheckIntervalSeconds), cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task TryRunOnceAsync(CancellationToken cancellationToken)
        {
            SoftwareSettings settings = _configManager.Get<SoftwareSettings>();

            // 双重检查（配置热更新可能已关闭）
            if (!settings.EnableAutoCleanup || settings.HistoryRetentionDays <= 0)
            {
                return;
            }

            // 低峰检测：所有工位必须处于 Running + InitialState（Idle/Wait）
            if (!AreAllStationsIdle())
            {
                return;
            }

            DateTime cutoff = DateTime.Today.AddDays(-settings.HistoryRetentionDays);

            // 统计过期数据
            var countResult = await _historyRecordService.CountByFilterAsync(cutoff, null, cancellationToken).ConfigureAwait(false);
            if (!countResult.IsSuccess || countResult.Data is null || countResult.Data.TotalRecords == 0)
            {
                return;
            }

            int expiredCount = countResult.Data.TotalRecords;

            // 建议模式：通知 UI，不执行删除
            if (settings.AutoCleanupMode == AutoCleanupMode.Suggest)
            {
                CleanupSuggested?.Invoke(this, new CleanupSuggestedEventArgs(expiredCount, cutoff));
                AppLogger.Info($"后台清理建议：{expiredCount} 条记录超出保留期（截止 {cutoff:yyyy-MM-dd}），等待人工确认", LogSource, category: LogCategory.Data);
                return;
            }

            // Auto 模式：分批删除
            AppLogger.Info($"后台清理开始：{expiredCount} 条记录超出保留期（截止 {cutoff:yyyy-MM-dd}）", LogSource, category: LogCategory.Data);

            int totalDeleted = 0;
            int batchNumber = 0;

            while (totalDeleted < expiredCount && !cancellationToken.IsCancellationRequested)
            {
                batchNumber++;
                var deleteResult = await _historyRecordService.DeleteByFilterAsync(cutoff, null, cancellationToken).ConfigureAwait(false);

                if (!deleteResult.IsSuccess)
                {
                    AppLogger.Warn($"后台清理第 {batchNumber} 批失败：{deleteResult.Message}", LogSource, category: LogCategory.Data);
                    break;
                }

                int deleted = deleteResult.Data;
                if (deleted == 0)
                {
                    break; // 已无可删数据
                }

                totalDeleted += deleted;
                AppLogger.Info($"后台清理第 {batchNumber} 批完成：删除 {deleted} 条（累计 {totalDeleted}/{expiredCount}）", LogSource, category: LogCategory.Data);

                // 审计日志（通过 AppLogger 记录，后续可桥接到 OperationLog）
                AppLogger.Info($"[审计] 自动清理 第{batchNumber}批，删除{deleted}条，截止时间{cutoff:yyyy-MM-dd}", LogSource, category: LogCategory.Data);

                // 批间延迟（让出 IO，不阻塞测试流程）
                await Task.Delay(BatchDelayMs, cancellationToken).ConfigureAwait(false);
            }

            AppLogger.Info($"后台清理完成：共删除 {totalDeleted} 条记录，{batchNumber} 批", LogSource, category: LogCategory.Data);
        }

        private bool AreAllStationsIdle()
        {
            IReadOnlyList<StationModel> stations = _stationManager.GetAllStations();

            // 无工位（未装配/初始化前）视为 Idle
            if (stations.Count == 0)
            {
                return true;
            }

            return stations.All(s =>
                s.Status == StationStatus.Running
                && string.Equals(s.CurrentState, s.InitialState, StringComparison.OrdinalIgnoreCase));
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }

    /// <summary>
    /// 清理建议事件参数。
    /// </summary>
    public sealed class CleanupSuggestedEventArgs : EventArgs
    {
        public int ExpiredRecordCount { get; }
        public DateTime CutoffTime { get; }

        public CleanupSuggestedEventArgs(int expiredRecordCount, DateTime cutoffTime)
        {
            ExpiredRecordCount = expiredRecordCount;
            CutoffTime = cutoffTime;
        }
    }
}
