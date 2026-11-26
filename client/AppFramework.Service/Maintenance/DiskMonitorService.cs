using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;

namespace AppFramework.Service.Maintenance
{
    /// <summary>
    /// 磁盘水位监控服务：定时检测历史库所在盘的可用空间，低于阈值时上报事件。
    /// 由组合根（App.xaml.cs）桥接到 AlarmCenter 进行 UI 告警展示。
    /// </summary>
    public sealed class DiskMonitorService
    {
        private const string LogSource = "DiskMonitor";
        private const string AlarmKey = "DISK|LowSpace";

        private readonly IConfigManager _configManager;
        private CancellationTokenSource? _cts;
        private Task? _monitorTask;

        /// <summary>磁盘空间不足时触发（可用空间 MB, 盘符）</summary>
        public event EventHandler<DiskLowSpaceEventArgs>? LowSpaceDetected;

        /// <summary>磁盘空间恢复正常时触发</summary>
        public event EventHandler? SpaceRecovered;

        private bool _isAlerting;

        public DiskMonitorService(IConfigManager configManager)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        }

        /// <summary>
        /// 启动定时监控（每 60 秒检测一次）。阈值 <= 0 时不启动。
        /// </summary>
        public void Start()
        {
            int threshold = _configManager.Get<SoftwareSettings>().DiskWarningThresholdMB;
            if (threshold <= 0)
            {
                AppLogger.Info("磁盘水位监控已禁用（阈值为 0）", LogSource, category: LogCategory.System);
                return;
            }

            _cts = new CancellationTokenSource();
            _monitorTask = Task.Run(() => MonitorLoopAsync(_cts.Token));
            AppLogger.Info($"磁盘水位监控已启动，阈值 {threshold}MB", LogSource, category: LogCategory.System);
        }

        /// <summary>
        /// 停止监控循环。
        /// </summary>
        public void Stop()
        {
            _cts?.Cancel();
            try
            {
                _monitorTask?.Wait(TimeSpan.FromSeconds(3));
            }
            catch (AggregateException) { /* 取消导致的正常退出 */ }
            _cts?.Dispose();
            _cts = null;
            _monitorTask = null;
        }

        private async Task MonitorLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    CheckDiskSpace();
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"磁盘检测异常：{ex.Message}", ex, LogSource, category: LogCategory.System);
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private void CheckDiskSpace()
        {
            int thresholdMB = _configManager.Get<SoftwareSettings>().DiskWarningThresholdMB;
            if (thresholdMB <= 0)
            {
                return;
            }

            string? dbPath = ResolveDatabasePath();
            if (string.IsNullOrEmpty(dbPath))
            {
                return;
            }

            try
            {
                string root = Path.GetPathRoot(dbPath) ?? string.Empty;
                if (string.IsNullOrEmpty(root))
                {
                    return;
                }

                DriveInfo drive = new(root);
                long availableMB = drive.AvailableFreeSpace / (1024 * 1024);

                if (availableMB < thresholdMB)
                {
                    if (!_isAlerting)
                    {
                        _isAlerting = true;
                        AppLogger.Warn($"磁盘空间不足：{root} 可用 {availableMB}MB，低于阈值 {thresholdMB}MB", LogSource, category: LogCategory.System);
                    }
                    LowSpaceDetected?.Invoke(this, new DiskLowSpaceEventArgs(root, availableMB, thresholdMB));
                }
                else
                {
                    if (_isAlerting)
                    {
                        _isAlerting = false;
                        AppLogger.Info($"磁盘空间恢复：{root} 可用 {availableMB}MB", LogSource, category: LogCategory.System);
                        SpaceRecovered?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"读取磁盘信息失败：{ex.Message}", ex, LogSource, category: LogCategory.System);
            }
        }

        private string? ResolveDatabasePath()
        {
            ConnectionSettings connSettings = _configManager.Get<ConnectionSettings>();
            if (connSettings.DatabaseType != DatabaseType.Sqlite)
            {
                // 非 SQLite 数据库无法直接检查磁盘空间，跳过
                return null;
            }
            return AppPathPlaceholder.GetDataSource(connSettings.DatabaseConnectionString);
        }
    }

    /// <summary>
    /// 磁盘空间不足事件参数。
    /// </summary>
    public sealed class DiskLowSpaceEventArgs : EventArgs
    {
        public DiskLowSpaceEventArgs(string driveRoot, long availableMB, long thresholdMB)
        {
            DriveRoot = driveRoot;
            AvailableMB = availableMB;
            ThresholdMB = thresholdMB;
        }

        /// <summary>盘符根路径（如 "D:\")</summary>
        public string DriveRoot { get; }

        /// <summary>当前可用空间（MB）</summary>
        public long AvailableMB { get; }

        /// <summary>配置的告警阈值（MB）</summary>
        public long ThresholdMB { get; }
    }
}
