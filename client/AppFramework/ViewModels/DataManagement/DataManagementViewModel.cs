using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.History;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Service.Maintenance;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Statistics;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.DataManagement
{
    /// <summary>
    /// 数据管理页面 ViewModel：历史数据清理（数据库）、测试数据文件与日志文件清理、配置文件备份。
    /// 删除链路：预览计数 → 确认 → 条件删除（数据库端执行，不加载实体）→ 统计服务内存同步 →
    /// 容量卡片刷新、数据统计页经事件自动刷新。
    /// </summary>
    public class DataManagementViewModel : ViewModelBase
    {
        private const string LogSource = "DataManagement";

        private readonly IHistoryRecordService _historyRecordService;
        private readonly IStatisticsService _statisticsService;
        private readonly IDataMaintenanceService _maintenanceService;
        private readonly IProfileManager _profileManager;
        private readonly IAppLogger _logger;
        private readonly IConfigManager _configManager;
        private readonly INotificationService _notification;
        private readonly Func<string, ModulePersistenceInfo?>? _modulePersistenceResolver;

        // 预览状态（清理历史用；清理条件变更时清除，防止确认文案与删除条件不一致）
        private int _previewRecords;
        private int _previewDatas;

        public DataManagementViewModel(
            IHistoryRecordService historyRecordService,
            IStatisticsService statisticsService,
            IDataMaintenanceService maintenanceService,
            IProfileManager profileManager,
            IAppLogger logger,
            IConfigManager configManager,
            IPermissionService permissionService,
            INotificationService notification,
            Func<string, ModulePersistenceInfo?>? modulePersistenceResolver = null)
        {
            _historyRecordService = historyRecordService ?? throw new ArgumentNullException(nameof(historyRecordService));
            _statisticsService = statisticsService ?? throw new ArgumentNullException(nameof(statisticsService));
            _maintenanceService = maintenanceService ?? throw new ArgumentNullException(nameof(maintenanceService));
            _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _notification = notification;
            _modulePersistenceResolver = modulePersistenceResolver;

            IsSqlite = _maintenanceService.IsSqlite;

            // 操作权限（响应式，随登录状态自动更新）
            _canCleanHistory = permissionService.ObservePermission(PermissionType.CleanHistoryData)
                .ToProperty(this, x => x.CanCleanHistory);
            _canCleanTestFiles = permissionService.ObservePermission(PermissionType.CleanTestDataFiles)
                .ToProperty(this, x => x.CanCleanTestFiles);
            _canCleanLogs = permissionService.ObservePermission(PermissionType.ClearSystemLog)
                .ToProperty(this, x => x.CanCleanLogs);
            _canCompactDatabase = permissionService.ObservePermission(PermissionType.CompactDatabase)
                .ToProperty(this, x => x.CanCompactDatabase);
            _canExportConfig = permissionService.ObservePermission(PermissionType.ExportButton)
                .ToProperty(this, x => x.CanExportConfig);

            // 命令可用性：全部操作要求非忙碌；清理历史额外要求已有有效预览；破坏性操作叠加对应操作权限
            IObservable<bool> canRun = this.WhenAnyValue(x => x.IsBusy).Select(busy => !busy);
            IObservable<bool> canCleanHistory = this.WhenAnyValue(
                x => x.IsBusy, x => x.HasHistoryPreview, x => x.CanCleanHistory,
                (busy, hasPreview, permitted) => !busy && hasPreview && permitted);
            IObservable<bool> canCleanTestFiles = this.WhenAnyValue(
                x => x.IsBusy, x => x.CanCleanTestFiles, (busy, permitted) => !busy && permitted);
            IObservable<bool> canCleanLogs = this.WhenAnyValue(
                x => x.IsBusy, x => x.CanCleanLogs, (busy, permitted) => !busy && permitted);
            IObservable<bool> canCompactDatabase = this.WhenAnyValue(
                x => x.IsBusy, x => x.CanCompactDatabase, (busy, permitted) => !busy && permitted);
            IObservable<bool> canExportConfig = this.WhenAnyValue(
                x => x.IsBusy, x => x.CanExportConfig, (busy, permitted) => !busy && permitted);

            // 统一清理可用性：至少勾选一种；勾选的类型须各自具备权限，勾选历史数据还须已有有效预览
            IObservable<bool> anySelected = this.WhenAnyValue(
                x => x.CleanHistorySelected, x => x.CleanTestFilesSelected, x => x.CleanLogsSelected,
                (h, t, l) => h || t || l);
            IObservable<bool> historyReady = this.WhenAnyValue(
                x => x.CleanHistorySelected, x => x.CanCleanHistory, x => x.HasHistoryPreview,
                (sel, permitted, hasPrev) => !sel || (permitted && hasPrev));
            IObservable<bool> testReady = this.WhenAnyValue(
                x => x.CleanTestFilesSelected, x => x.CanCleanTestFiles,
                (sel, permitted) => !sel || permitted);
            IObservable<bool> logsReady = this.WhenAnyValue(
                x => x.CleanLogsSelected, x => x.CanCleanLogs,
                (sel, permitted) => !sel || permitted);
            IObservable<bool> canPreviewSelected = canRun.CombineLatest(anySelected, (run, sel) => run && sel);
            IObservable<bool> canCleanSelected = canRun.CombineLatest(
                anySelected, historyReady, testReady, logsReady,
                (run, sel, hr, tr, lr) => run && sel && hr && tr && lr);

            RefreshCommand = ReactiveCommand.CreateFromTask(RefreshWithButtonStateAsync, canRun);
            PreviewHistoryCommand = ReactiveCommand.CreateFromTask(PreviewHistoryAsync, canRun);
            CleanHistoryCommand = ReactiveCommand.CreateFromTask(CleanHistoryAsync, canCleanHistory);
            ExportAndCleanHistoryCommand = ReactiveCommand.CreateFromTask(ExportAndCleanHistoryAsync, canCleanHistory);
            CompactDatabaseCommand = ReactiveCommand.CreateFromTask(CompactDatabaseAsync, canCompactDatabase);
            PreviewTestFilesCommand = ReactiveCommand.CreateFromTask(() => PreviewDirectoryAsync(true), canRun);
            CleanTestFilesCommand = ReactiveCommand.CreateFromTask(() => CleanDirectoryAsync(true), canCleanTestFiles);
            ExportAndCleanTestFilesCommand = ReactiveCommand.CreateFromTask(() => ExportAndCleanDirectoryAsync(true), canCleanTestFiles);
            OpenTestDataDirectoryCommand = ReactiveCommand.Create(() => OpenDirectory(TestDataPath));
            PreviewLogsCommand = ReactiveCommand.CreateFromTask(() => PreviewDirectoryAsync(false), canRun);
            CleanLogsCommand = ReactiveCommand.CreateFromTask(() => CleanDirectoryAsync(false), canCleanLogs);
            ExportAndCleanLogsCommand = ReactiveCommand.CreateFromTask(() => ExportAndCleanDirectoryAsync(false), canCleanLogs);
            OpenLogDirectoryCommand = ReactiveCommand.Create(() => OpenDirectory(LogPath));
            OpenConfigDirectoryCommand = ReactiveCommand.Create(() => OpenDirectory(ConfigPath));
            ExportConfigCommand = ReactiveCommand.CreateFromTask(ExportConfigAsync, canExportConfig);
            OpenProfileDirectoryCommand = ReactiveCommand.Create(() => OpenDirectory(ProfilePath));
            ExportProfileCommand = ReactiveCommand.CreateFromTask(ExportProfileBackupAsync, canExportConfig);

            // 统一清理入口（底部功能栏，作用于所有勾选的数据类型）
            PreviewSelectedCommand = ReactiveCommand.CreateFromTask(PreviewSelectedAsync, canPreviewSelected);
            ExportAndCleanSelectedCommand = ReactiveCommand.CreateFromTask(ExportAndCleanSelectedAsync, canCleanSelected);
            CleanSelectedCommand = ReactiveCommand.CreateFromTask(CleanSelectedAsync, canCleanSelected);

            // 临时数据页（Tab3）：刷新与「清理选中」（至少勾选一项方可执行，破坏性操作前置忙碌门禁）
            IObservable<bool> canCleanTemp = this.WhenAnyValue(
                x => x.IsBusy, x => x.HasAnyTempSelected, (busy, any) => !busy && any);
            RefreshTempCommand = ReactiveCommand.CreateFromTask(RefreshTempWithButtonStateAsync, canRun);
            CleanTempCommand = ReactiveCommand.CreateFromTask(CleanTempAsync, canCleanTemp);

            // C6: 从配置读取默认保留天数（0 = 无限期，显示为 90 供手动清理使用）
            int configRetention = _configManager.Get<SoftwareSettings>().HistoryRetentionDays;
            _retentionDays = configRetention > 0 ? configRetention : 90;

            // 首次进入异步加载容量与目录用量（内部捕获异常，不影响页面打开）
            _ = RefreshAllAsync();
        }

        #region 状态

        private bool _isBusy;

        /// <summary>是否正在执行扫描/清理/压缩（所有命令的可用性前置）</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
        }

        /// <summary>当前数据库是否为 SQLite（压缩按钮可见性）</summary>
        public bool IsSqlite { get; }

        private bool _isCompacting;

        /// <summary>是否正在压缩数据库（压缩期间用进度遮罩覆盖底部功能栏并隐藏按钮）</summary>
        public bool IsCompacting
        {
            get => _isCompacting;
            private set => this.RaiseAndSetIfChanged(ref _isCompacting, value);
        }

        private SaveButtonState _refreshButtonState = SaveButtonState.Default;

        /// <summary>刷新按钮提交状态（Saving 显示加载圈，完成/失败后自动复位）</summary>
        public SaveButtonState RefreshButtonState
        {
            get => _refreshButtonState;
            set => this.RaiseAndSetIfChanged(ref _refreshButtonState, value);
        }

        private SaveButtonState _tempRefreshButtonState = SaveButtonState.Default;

        /// <summary>临时数据页刷新按钮提交状态（独立于全局刷新按钮）</summary>
        public SaveButtonState TempRefreshButtonState
        {
            get => _tempRefreshButtonState;
            set => this.RaiseAndSetIfChanged(ref _tempRefreshButtonState, value);
        }

        #endregion

        #region 清理类型选择（数据清理页统一入口）

        private bool _cleanHistorySelected;

        /// <summary>是否勾选「历史数据」参与统一清理</summary>
        public bool CleanHistorySelected
        {
            get => _cleanHistorySelected;
            set => this.RaiseAndSetIfChanged(ref _cleanHistorySelected, value);
        }

        private bool _cleanTestFilesSelected;

        /// <summary>是否勾选「测试数据文件」参与统一清理</summary>
        public bool CleanTestFilesSelected
        {
            get => _cleanTestFilesSelected;
            set => this.RaiseAndSetIfChanged(ref _cleanTestFilesSelected, value);
        }

        private bool _cleanLogsSelected;

        /// <summary>是否勾选「日志文件」参与统一清理</summary>
        public bool CleanLogsSelected
        {
            get => _cleanLogsSelected;
            set => this.RaiseAndSetIfChanged(ref _cleanLogsSelected, value);
        }

        #endregion

        #region 操作权限（响应式，随登录状态自动更新）

        private readonly ObservableAsPropertyHelper<bool> _canCleanHistory;
        private readonly ObservableAsPropertyHelper<bool> _canCleanTestFiles;
        private readonly ObservableAsPropertyHelper<bool> _canCleanLogs;
        private readonly ObservableAsPropertyHelper<bool> _canCompactDatabase;
        private readonly ObservableAsPropertyHelper<bool> _canExportConfig;

        /// <summary>历史数据清理权限（立即清理与导出后清理共用）</summary>
        public bool CanCleanHistory => _canCleanHistory.Value;

        /// <summary>测试数据文件清理权限（立即清理与导出后清理共用）</summary>
        public bool CanCleanTestFiles => _canCleanTestFiles.Value;

        /// <summary>日志清理权限（复用系统日志清理权限）</summary>
        public bool CanCleanLogs => _canCleanLogs.Value;

        /// <summary>数据库压缩权限</summary>
        public bool CanCompactDatabase => _canCompactDatabase.Value;

        /// <summary>配置导出权限（复用导出按钮权限）</summary>
        public bool CanExportConfig => _canExportConfig.Value;

        #endregion

        #region 历史数据（Tab1）

        private string _totalRecordsText = "-";

        /// <summary>历史记录总数显示文本</summary>
        public string TotalRecordsText
        {
            get => _totalRecordsText;
            private set => this.RaiseAndSetIfChanged(ref _totalRecordsText, value);
        }

        private string _totalDatasText = "-";

        /// <summary>载荷数据行总数显示文本</summary>
        public string TotalDatasText
        {
            get => _totalDatasText;
            private set => this.RaiseAndSetIfChanged(ref _totalDatasText, value);
        }

        private string _databaseSizeText = "-";

        /// <summary>数据库文件占用显示文本（非 SQLite 显示"—"）</summary>
        public string DatabaseSizeText
        {
            get => _databaseSizeText;
            private set => this.RaiseAndSetIfChanged(ref _databaseSizeText, value);
        }

        private double _retentionDays;

        /// <summary>保留最近天数（清理早于该天数的记录；0 = 无限期保留，不自动删除）</summary>
        public double RetentionDays
        {
            get => _retentionDays;
            set
            {
                if (value == _retentionDays)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _retentionDays, value);
                ClearHistoryPreview();
            }
        }

        /// <summary>配置项是否启用无限期保留（HistoryRetentionDays = 0 时为 true，UI 显示提示文本）</summary>
        public bool IsInfiniteRetention => _configManager.Get<SoftwareSettings>().HistoryRetentionDays == 0;

        private int _resultFilterIndex;

        /// <summary>结果过滤（0=全部、1=仅 OK、2=仅 NG）</summary>
        public int ResultFilterIndex
        {
            get => _resultFilterIndex;
            set
            {
                if (value == _resultFilterIndex)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _resultFilterIndex, value);
                ClearHistoryPreview();
            }
        }

        private string _previewHistoryText = string.Empty;

        /// <summary>历史清理预览结果文本</summary>
        public string PreviewHistoryText
        {
            get => _previewHistoryText;
            private set => this.RaiseAndSetIfChanged(ref _previewHistoryText, value);
        }

        private bool _hasHistoryPreview;

        /// <summary>是否存在有效的预览结果（清理按钮可用性）</summary>
        public bool HasHistoryPreview
        {
            get => _hasHistoryPreview;
            private set => this.RaiseAndSetIfChanged(ref _hasHistoryPreview, value);
        }

        #endregion

        #region 测试数据文件 / 日志文件（Tab2/Tab3）

        private string? _testDataPath;

        /// <summary>测试数据文件根目录（未配置时为空）</summary>
        public string? TestDataPath
        {
            get => _testDataPath;
            private set => this.RaiseAndSetIfChanged(ref _testDataPath, value);
        }

        private string _testDataUsageText = "-";

        /// <summary>测试数据目录用量显示文本（文件数 + 总大小）</summary>
        public string TestDataUsageText
        {
            get => _testDataUsageText;
            private set => this.RaiseAndSetIfChanged(ref _testDataUsageText, value);
        }

        private double _testFileDays = 30;

        /// <summary>测试数据文件清理天数（删除早于该天数的文件）</summary>
        public double TestFileDays
        {
            get => _testFileDays;
            set
            {
                if (value == _testFileDays)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _testFileDays, value);
                TestFilePreviewText = string.Empty;
            }
        }

        private string _testFilePreviewText = string.Empty;

        /// <summary>测试数据文件清理预览文本</summary>
        public string TestFilePreviewText
        {
            get => _testFilePreviewText;
            private set => this.RaiseAndSetIfChanged(ref _testFilePreviewText, value);
        }

        private string? _logPath;

        /// <summary>日志文件根目录</summary>
        public string? LogPath
        {
            get => _logPath;
            private set => this.RaiseAndSetIfChanged(ref _logPath, value);
        }

        private string _logUsageText = "-";

        /// <summary>日志目录用量显示文本（文件数 + 总大小）</summary>
        public string LogUsageText
        {
            get => _logUsageText;
            private set => this.RaiseAndSetIfChanged(ref _logUsageText, value);
        }

        private double _logDays = 30;

        /// <summary>日志文件清理天数（删除早于该天数的文件）</summary>
        public double LogDays
        {
            get => _logDays;
            set
            {
                if (value == _logDays)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _logDays, value);
                LogPreviewText = string.Empty;
            }
        }

        private string _logPreviewText = string.Empty;

        /// <summary>日志文件清理预览文本</summary>
        public string LogPreviewText
        {
            get => _logPreviewText;
            private set => this.RaiseAndSetIfChanged(ref _logPreviewText, value);
        }

        #endregion

        #region 配置信息（Tab4）

        private string? _configPath;

        /// <summary>配置根目录</summary>
        public string? ConfigPath
        {
            get => _configPath;
            private set => this.RaiseAndSetIfChanged(ref _configPath, value);
        }

        /// <summary>配置文件列表（相对路径/大小/修改时间）</summary>
        public ObservableCollection<ConfigFileItem> ConfigFiles { get; } = [];

        private string? _profilePath;

        /// <summary>档案（Profile）存储目录</summary>
        public string? ProfilePath
        {
            get => _profilePath;
            private set => this.RaiseAndSetIfChanged(ref _profilePath, value);
        }

        /// <summary>档案文件列表（名称/大小/修改时间）</summary>
        public ObservableCollection<ConfigFileItem> ProfileFiles { get; } = [];

        #endregion

        #region 临时数据（Tab3）

        /// <summary>已订阅 IsSelected 变更的分类行（刷新前退订，防事件泄漏）</summary>
        private readonly List<TempCategoryRow> _tempRowSubscriptions = [];

        /// <summary>临时数据分类列表（可勾选清理）</summary>
        public ObservableCollection<TempCategoryRow> TempCategories { get; } = [];

        private string _tempTotalSizeText = "-";

        /// <summary>临时数据合计文本（共 N 项，合计 X）</summary>
        public string TempTotalSizeText
        {
            get => _tempTotalSizeText;
            private set => this.RaiseAndSetIfChanged(ref _tempTotalSizeText, value);
        }

        private bool _hasAnyTempSelected;

        /// <summary>是否已勾选至少一个临时分类（清理按钮可用性）</summary>
        public bool HasAnyTempSelected
        {
            get => _hasAnyTempSelected;
            private set => this.RaiseAndSetIfChanged(ref _hasAnyTempSelected, value);
        }

        /// <summary>刷新临时数据分类列表</summary>
        public ReactiveCommand<RxVoid, RxVoid> RefreshTempCommand { get; }

        /// <summary>清理选中的临时分类（更新器持有分类二次确认后执行）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CleanTempCommand { get; }

        #endregion

        #region 命令

        /// <summary>刷新全部容量与目录用量</summary>
        public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }

        /// <summary>预览历史清理（统计将删除的记录数与载荷行数）</summary>
        public ReactiveCommand<RxVoid, RxVoid> PreviewHistoryCommand { get; }

        /// <summary>立即清理历史记录（确认后执行，数据库端删除并同步统计）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CleanHistoryCommand { get; }

        /// <summary>导出后清理历史记录（打包导出 Zip，导出成功后才删除）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportAndCleanHistoryCommand { get; }

        /// <summary>压缩数据库（仅 SQLite，WAL 检查点 + VACUUM）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CompactDatabaseCommand { get; }

        /// <summary>预览测试数据文件清理</summary>
        public ReactiveCommand<RxVoid, RxVoid> PreviewTestFilesCommand { get; }

        /// <summary>清理测试数据文件</summary>
        public ReactiveCommand<RxVoid, RxVoid> CleanTestFilesCommand { get; }

        /// <summary>导出后清理测试数据文件（复制到备份目录，复制成功后才删除）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportAndCleanTestFilesCommand { get; }

        /// <summary>打开测试数据目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenTestDataDirectoryCommand { get; }

        /// <summary>预览日志文件清理</summary>
        public ReactiveCommand<RxVoid, RxVoid> PreviewLogsCommand { get; }

        /// <summary>清理日志文件</summary>
        public ReactiveCommand<RxVoid, RxVoid> CleanLogsCommand { get; }

        /// <summary>导出后清理日志文件（复制到备份目录，复制成功后才删除）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportAndCleanLogsCommand { get; }

        /// <summary>打开日志目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenLogDirectoryCommand { get; }

        /// <summary>打开配置目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenConfigDirectoryCommand { get; }

        /// <summary>导出配置备份（zip）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportConfigCommand { get; }

        /// <summary>打开档案目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenProfileDirectoryCommand { get; }

        /// <summary>导出档案备份（全部档案打包为单个 JSON）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportProfileCommand { get; }

        /// <summary>统一预览（对勾选的数据类型逐个预览）</summary>
        public ReactiveCommand<RxVoid, RxVoid> PreviewSelectedCommand { get; }

        /// <summary>统一导出后清理（对勾选的数据类型逐个执行）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportAndCleanSelectedCommand { get; }

        /// <summary>统一立即清理（对勾选的数据类型逐个执行）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CleanSelectedCommand { get; }

        #endregion

        #region 刷新

        /// <summary>刷新全部：容量卡片 + 测试数据/日志目录用量 + 配置文件列表</summary>
        private async Task RefreshAllAsync()
        {
            IsBusy = true;
            try
            {
                await RefreshHistoryCardsAsync();
                await RefreshDirectoryUsagesAsync();
                await RefreshConfigFilesAsync();
                await RefreshProfileFilesAsync();
                await RefreshTempAsync();
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["DM_RefreshFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>刷新历史容量卡片：记录总数、载荷行数、数据库占用</summary>
        private async Task RefreshHistoryCardsAsync()
        {
            ServiceOperateResult<HistoryRecordCountInfo> result = await _historyRecordService.CountByFilterAsync(null, null);
            if (result.IsSuccess)
            {
                TotalRecordsText = result.Data.TotalRecords.ToString("N0");
                TotalDatasText = result.Data.TotalDatas.ToString("N0");
            }
            else
            {
                _logger.Error(string.Format(LanguageManager.Instance["DM_RefreshFailedFormat"], result.Message), result.Exception, LogSource, category: LogCategory.Data);
            }

            if (IsSqlite)
            {
                long size = await _maintenanceService.GetDatabaseSizeAsync();
                DatabaseSizeText = FormatSize(size);
            }
            else
            {
                DatabaseSizeText = LanguageManager.Instance["DM_NotAvailable"];
            }
        }

        /// <summary>刷新测试数据与日志目录的路径和用量</summary>
        private async Task RefreshDirectoryUsagesAsync()
        {
            TestDataPath = _maintenanceService.TestDataRootPath;
            LogPath = _maintenanceService.LogRootPath;
            ConfigPath = _maintenanceService.ConfigRootPath;
            ProfilePath = _profileManager.ProfilesDirectory;

            TestDataUsageText = await BuildUsageTextAsync(TestDataPath);
            LogUsageText = await BuildUsageTextAsync(LogPath);
        }

        /// <summary>刷新配置文件列表（相对路径、大小、修改时间；目录不存在时列表为空）</summary>
        private async Task RefreshConfigFilesAsync()
        {
            string? root = ConfigPath;
            if (string.IsNullOrWhiteSpace(root))
            {
                ConfigFiles.Clear();
                return;
            }

            List<ConfigFileItem> items = await Task.Run(() =>
            {
                List<ConfigFileItem> list = [];
                if (!Directory.Exists(root))
                {
                    return list;
                }

                foreach (string file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
                {
                    FileInfo info = new(file);
                    if (!info.Exists)
                    {
                        continue;
                    }
                    list.Add(new ConfigFileItem
                    {
                        FileName = Path.GetRelativePath(root, file),
                        SizeText = FormatSize(info.Length),
                        ModifiedText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }
                return list;
            });

            ConfigFiles.Clear();
            foreach (ConfigFileItem item in items.OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase))
            {
                ConfigFiles.Add(item);
            }
        }

        /// <summary>刷新档案文件列表（递归扫描 Profiles 目录 *.json；档案按测试模块分区存于一级子目录，相对路径展示所属模块；目录不存在时列表为空）</summary>
        private async Task RefreshProfileFilesAsync()
        {
            string? root = ProfilePath;
            if (string.IsNullOrWhiteSpace(root))
            {
                ProfileFiles.Clear();
                return;
            }

            List<ConfigFileItem> items = await Task.Run(() =>
            {
                List<ConfigFileItem> list = [];
                if (!Directory.Exists(root))
                {
                    return list;
                }

                // 档案按测试模块分区存放：根目录为遗留/未分类档案，一级子目录名即 ModuleId，
                // 每档案一个 {档案名}.json。递归枚举并以相对路径展示所属模块。
                foreach (string file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
                {
                    FileInfo info = new(file);
                    if (!info.Exists)
                    {
                        continue;
                    }
                    list.Add(new ConfigFileItem
                    {
                        FileName = Path.GetRelativePath(root, file),
                        SizeText = FormatSize(info.Length),
                        ModifiedText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }
                return list;
            });

            ProfileFiles.Clear();
            foreach (ConfigFileItem item in items.OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase))
            {
                ProfileFiles.Add(item);
            }
        }

        /// <summary>导出档案备份：将当前全部档案打包写入单个 JSON（与档案导入格式兼容，可再导入）</summary>
        private async Task ExportProfileBackupAsync()
        {
            IReadOnlyList<string> names = _profileManager.GetAllProfileNames();
            if (names.Count == 0)
            {
                _notification.Info(LanguageManager.Instance["DM_NoProfileToExport"]);
                return;
            }

            Microsoft.Win32.SaveFileDialog dialog = new()
            {
                Title = LanguageManager.Instance["DM_ExportProfileButton"],
                Filter = "Json (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = $"ProfileBackup_{DateTime.Now:yyyyMMdd_HHmmss}.json",
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            IsBusy = true;
            try
            {
                string filePath = dialog.FileName;
                await Task.Run(() => _profileManager.ExportProfilesToFile(names, filePath));
                _notification.Success(string.Format(LanguageManager.Instance["DM_ExportProfileSuccessFormat"], filePath));
                _logger.Info(string.Format(LanguageManager.Instance["DM_ExportProfileSuccessFormat"], filePath), LogSource, category: LogCategory.Data);
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_ExportProfileFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_ExportProfileFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>构建目录用量文本；目录未配置或不存在时返回"—"</summary>
        private async Task<string> BuildUsageTextAsync(string? root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return LanguageManager.Instance["DM_NotAvailable"];
            }

            DirectoryUsageInfo usage = await _maintenanceService.ScanDirectoryAsync(root, null);
            return string.Format(LanguageManager.Instance["DM_UsageFormat"], usage.FileCount, FormatSize(usage.TotalBytes));
        }

        #endregion

        #region 历史数据清理

        /// <summary>预览历史清理：按当前条件统计匹配的主表记录数与载荷行数</summary>
        private async Task PreviewHistoryAsync()
        {
            IsBusy = true;
            try
            {
                ServiceOperateResult<HistoryRecordCountInfo> result = await _historyRecordService
                    .CountByFilterAsync(GetCutoff(), GetResultFilter());
                if (!result.IsSuccess)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_PreviewFailedFormat"], result.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_PreviewFailedFormat"], result.Message), result.Exception, LogSource, category: LogCategory.Data);
                    return;
                }

                _previewRecords = result.Data.MatchingRecords;
                _previewDatas = result.Data.MatchingDatas;
                HasHistoryPreview = _previewRecords > 0;
                PreviewHistoryText = HasHistoryPreview
                    ? string.Format(LanguageManager.Instance["DM_PreviewHistoryFormat"], _previewRecords, _previewDatas)
                    : LanguageManager.Instance["DM_PreviewNothing"];
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_PreviewFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_PreviewFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// 清理历史：C9 先导出后清理默认路径。确认“是否先导出”→若导出则调用 ExportAndCleanHistoryAsync，
        /// 否则执行纯删除流程：确认 → 预取将被删除的 ID → 事务内删除载荷与主表 → 同步统计服务内存 → 刷新卡片。
        /// </summary>
        private async Task CleanHistoryAsync()
        {
            if (!HasHistoryPreview)
            {
                return;
            }

            // C9: 强制弹出"是否先导出"对话框（默认"是"）
            MessageBoxResult exportFirst = AppFramework.UI.Controls.AntMessageBox.Show(
                "清理前是否先导出备份？(推荐)",
                LanguageManager.Instance["DM_ConfirmCleanTitle"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (exportFirst == MessageBoxResult.Yes)
            {
                await ExportAndCleanHistoryAsync();
                return;
            }

            MessageBoxResult confirm = AppFramework.UI.Controls.AntMessageBox.Show(
                string.Format(LanguageManager.Instance["DM_ConfirmCleanHistoryFormat"], _previewRecords, _previewDatas),
                LanguageManager.Instance["DM_ConfirmCleanTitle"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            IsBusy = true;
            try
            {
                DateTime cutoff = GetCutoff();
                ResultType? filter = GetResultFilter();

                ServiceOperateResult<List<Guid>> idsResult = await _historyRecordService.QueryIdsByFilterAsync(cutoff, filter);
                if (!idsResult.IsSuccess)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_CleanHistoryFailedFormat"], idsResult.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_CleanHistoryFailedFormat"], idsResult.Message), idsResult.Exception, LogSource, category: LogCategory.Data);
                    return;
                }
                if (idsResult.Data.Count == 0)
                {
                    ClearHistoryPreview();
                    _notification.Info(LanguageManager.Instance["DM_PreviewNothing"]);
                    return;
                }

                ServiceOperateResult<int> deleteResult = await _historyRecordService.DeleteByFilterAsync(cutoff, filter);
                if (!deleteResult.IsSuccess)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_CleanHistoryFailedFormat"], deleteResult.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_CleanHistoryFailedFormat"], deleteResult.Message), deleteResult.Exception, LogSource, category: LogCategory.Data);
                    return;
                }

                // 同步统计服务内存（触发 StatisticsChanged，数据统计页自动刷新）
                _statisticsService.RemoveRecords(idsResult.Data);

                _notification.Success(string.Format(LanguageManager.Instance["DM_CleanHistorySuccessFormat"], deleteResult.Data));
                _logger.Info(string.Format(LanguageManager.Instance["DM_CleanHistorySuccessFormat"], deleteResult.Data), LogSource, category: LogCategory.Data);

                ClearHistoryPreview();
                await RefreshHistoryCardsAsync();
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_CleanHistoryFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_CleanHistoryFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// 导出后清理历史：选择备份目录 → 确认 → 按清理条件查询并打包导出为 Zip →
        /// 导出成功后才执行删除（导出失败不删除任何数据）。查询谓词为记录时间不大于截止时间，
        /// 删除谓词为严格早于，导出前在内存端严格过滤以与删除范围对齐。
        /// </summary>
        private async Task ExportAndCleanHistoryAsync()
        {
            if (!HasHistoryPreview)
            {
                return;
            }

            // 选择备份目录（用户取消则中止）
            string? destination = SelectBackupFolder(LanguageManager.Instance["DM_SelectBackupFolderTitle"]);
            if (string.IsNullOrWhiteSpace(destination))
            {
                return;
            }

            MessageBoxResult confirm = AppFramework.UI.Controls.AntMessageBox.Show(
                string.Format(LanguageManager.Instance["DM_ConfirmExportCleanHistoryFormat"], _previewRecords, _previewDatas, destination),
                LanguageManager.Instance["DM_ConfirmCleanTitle"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            IsBusy = true;
            try
            {
                DateTime cutoff = GetCutoff();
                ResultType? filter = GetResultFilter();

                // 查询含边界（≤ 截止时间），内存端严格过滤（< 截止时间）对齐删除谓词
                ServiceOperateResult<List<HistoryRecord>> queryResult = await _historyRecordService
                    .QueryHistoryRecordsAsync(null, filter, null, null, null, null, cutoff);
                if (!queryResult.IsSuccess)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], queryResult.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], queryResult.Message), queryResult.Exception, LogSource, category: LogCategory.Data);
                    return;
                }

                List<HistoryRecord> records = queryResult.Data.Where(record => record.RecordTime < cutoff).ToList();
                if (records.Count == 0)
                {
                    ClearHistoryPreview();
                    _notification.Info(LanguageManager.Instance["DM_PreviewNothing"]);
                    return;
                }

                // 打包导出（Zip）；导出失败时不执行任何删除
                string zipPath = Path.Combine(
                    destination, $"{LanguageManager.Instance["DM_HistoryBackupPrefix"]}_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
                try
                {
                    await HistoryRecordPackageExporter.ExportZipAsync(_historyRecordService, records, zipPath, modulePersistenceResolver: _modulePersistenceResolver);
                }
                catch (Exception ex)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_ExportFailedNoCleanFormat"], ex.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_ExportFailedNoCleanFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
                    return;
                }

                // 预取待删除 ID（供统计服务同步，与删除条件一致）
                ServiceOperateResult<List<Guid>> idsResult = await _historyRecordService.QueryIdsByFilterAsync(cutoff, filter);
                if (!idsResult.IsSuccess)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_ExportDoneCleanFailedFormat"], zipPath, idsResult.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_ExportDoneCleanFailedFormat"], zipPath, idsResult.Message), idsResult.Exception, LogSource, category: LogCategory.Data);
                    return;
                }

                ServiceOperateResult<int> deleteResult = await _historyRecordService.DeleteByFilterAsync(cutoff, filter);
                if (!deleteResult.IsSuccess)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_ExportDoneCleanFailedFormat"], zipPath, deleteResult.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_ExportDoneCleanFailedFormat"], zipPath, deleteResult.Message), deleteResult.Exception, LogSource, category: LogCategory.Data);
                    return;
                }

                // 同步统计服务内存（触发 StatisticsChanged，数据统计页自动刷新）
                _statisticsService.RemoveRecords(idsResult.Data);

                string summary = string.Format(
                    LanguageManager.Instance["DM_ExportCleanHistorySuccessFormat"], records.Count, zipPath, deleteResult.Data);
                _notification.Success(summary);
                _logger.Info(summary, LogSource, category: LogCategory.Data);

                ClearHistoryPreview();
                await RefreshHistoryCardsAsync();
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>压缩数据库（确认后执行 WAL 检查点 + VACUUM，完成后刷新容量卡片）</summary>
        private async Task CompactDatabaseAsync()
        {
            MessageBoxResult confirm = AppFramework.UI.Controls.AntMessageBox.Show(
                LanguageManager.Instance["DM_CompactConfirm"],
                LanguageManager.Instance["DM_CompactButton"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            IsBusy = true;
            IsCompacting = true;
            try
            {
                ServiceOperateResult result = await _maintenanceService.CompactDatabaseAsync();
                if (result.IsSuccess)
                {
                    _notification.Success(LanguageManager.Instance["DM_CompactSuccess"]);
                    _logger.Info(LanguageManager.Instance["DM_CompactSuccess"], LogSource, category: LogCategory.Data);
                    await RefreshHistoryCardsAsync();
                }
                else
                {
                    _notification.Error(string.Format(LanguageManager.Instance["DM_CompactFailedFormat"], result.Message));
                    _logger.Error(string.Format(LanguageManager.Instance["DM_CompactFailedFormat"], result.Message), result.Exception, LogSource, category: LogCategory.Data);
                }
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_CompactFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_CompactFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsCompacting = false;
                IsBusy = false;
            }
        }

        #region 统一清理入口

        private bool AnyCleanTypeSelected() => CleanHistorySelected || CleanTestFilesSelected || CleanLogsSelected;

        /// <summary>统一预览：对每个勾选的数据类型执行各自的预览统计</summary>
        private async Task PreviewSelectedAsync()
        {
            if (!AnyCleanTypeSelected())
            {
                _notification.Warning(LanguageManager.Instance["DM_SelectAtLeastOneType"]);
                return;
            }

            if (CleanHistorySelected)
            {
                await PreviewHistoryAsync();
            }
            if (CleanTestFilesSelected)
            {
                await PreviewDirectoryAsync(true);
            }
            if (CleanLogsSelected)
            {
                await PreviewDirectoryAsync(false);
            }
        }

        /// <summary>统一立即清理：对每个勾选的数据类型执行各自的清理</summary>
        private async Task CleanSelectedAsync()
        {
            if (!AnyCleanTypeSelected())
            {
                _notification.Warning(LanguageManager.Instance["DM_SelectAtLeastOneType"]);
                return;
            }

            if (CleanHistorySelected)
            {
                await CleanHistoryAsync();
            }
            if (CleanTestFilesSelected)
            {
                await CleanDirectoryAsync(true);
            }
            if (CleanLogsSelected)
            {
                await CleanDirectoryAsync(false);
            }
        }

        /// <summary>统一导出后清理：对每个勾选的数据类型执行各自的导出后清理</summary>
        private async Task ExportAndCleanSelectedAsync()
        {
            if (!AnyCleanTypeSelected())
            {
                _notification.Warning(LanguageManager.Instance["DM_SelectAtLeastOneType"]);
                return;
            }

            if (CleanHistorySelected)
            {
                await ExportAndCleanHistoryAsync();
            }
            if (CleanTestFilesSelected)
            {
                await ExportAndCleanDirectoryAsync(true);
            }
            if (CleanLogsSelected)
            {
                await ExportAndCleanDirectoryAsync(false);
            }
        }

        /// <summary>带加载圈的刷新：置 Saving→执行→Success（RefreshAllAsync 内部已捕获异常）</summary>
        private async Task RefreshWithButtonStateAsync()
        {
            RefreshButtonState = SaveButtonState.Saving;
            await RefreshAllAsync();
            RefreshButtonState = SaveButtonState.Success;
        }

        #endregion

        /// <summary>清理截止时间 = 今天零点往前推 N 天</summary>
        private DateTime GetCutoff() => DateTime.Today.AddDays(-RetentionDays);

        /// <summary>结果过滤映射：0=全部（null）、1=仅 OK、2=仅 NG</summary>
        private ResultType? GetResultFilter() => ResultFilterIndex switch
        {
            1 => ResultType.OK,
            2 => ResultType.NG,
            _ => null
        };

        /// <summary>清除历史预览状态（清理条件变更或清理完成后调用）</summary>
        private void ClearHistoryPreview()
        {
            _previewRecords = 0;
            _previewDatas = 0;
            HasHistoryPreview = false;
            PreviewHistoryText = string.Empty;
        }

        #endregion

        #region 目录清理（测试数据 / 日志）

        /// <summary>预览目录清理：扫描早于截止时间的文件数与可释放字节数</summary>
        private async Task PreviewDirectoryAsync(bool isTestData)
        {
            string? root = isTestData ? TestDataPath : LogPath;
            double days = isTestData ? TestFileDays : LogDays;
            if (string.IsNullOrWhiteSpace(root))
            {
                _notification.Warning(LanguageManager.Instance["DM_DirNotExist"]);
                return;
            }

            IsBusy = true;
            try
            {
                DirectoryUsageInfo usage = await _maintenanceService.ScanDirectoryAsync(root, DateTime.Today.AddDays(-days));
                string text = usage.MatchingCount > 0
                    ? string.Format(LanguageManager.Instance["DM_PreviewFilesFormat"], usage.MatchingCount, FormatSize(usage.MatchingBytes))
                    : LanguageManager.Instance["DM_PreviewNothing"];
                if (isTestData)
                {
                    TestFilePreviewText = text;
                }
                else
                {
                    LogPreviewText = text;
                }
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_PreviewFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_PreviewFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// 清理目录：重新扫描取数（预览可能已过期）→ 确认 → 删除早于截止时间的文件
        /// （占用文件跳过并计数）→ 刷新用量。
        /// </summary>
        private async Task CleanDirectoryAsync(bool isTestData)
        {
            string? root = isTestData ? TestDataPath : LogPath;
            double days = isTestData ? TestFileDays : LogDays;
            if (string.IsNullOrWhiteSpace(root))
            {
                _notification.Warning(LanguageManager.Instance["DM_DirNotExist"]);
                return;
            }

            IsBusy = true;
            try
            {
                DateTime cutoff = DateTime.Today.AddDays(-days);
                DirectoryUsageInfo usage = await _maintenanceService.ScanDirectoryAsync(root, cutoff);
                if (usage.MatchingCount == 0)
                {
                    _notification.Info(LanguageManager.Instance["DM_PreviewNothing"]);
                    return;
                }

                MessageBoxResult confirm = AppFramework.UI.Controls.AntMessageBox.Show(
                    string.Format(LanguageManager.Instance["DM_ConfirmCleanFilesFormat"], usage.MatchingCount, FormatSize(usage.MatchingBytes)),
                    LanguageManager.Instance["DM_ConfirmCleanTitle"],
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                {
                    return;
                }

                DirectoryCleanResult result = await _maintenanceService.CleanDirectoryAsync(root, cutoff);
                string summary = string.Format(
                    LanguageManager.Instance["DM_CleanFilesSuccessFormat"],
                    result.DeletedCount,
                    FormatSize(result.FreedBytes),
                    result.SkippedCount);
                _notification.Success(summary);
                _logger.Info(summary, LogSource, category: LogCategory.Data);

                // 刷新对应目录的用量与预览
                if (isTestData)
                {
                    TestFilePreviewText = string.Empty;
                    TestDataUsageText = await BuildUsageTextAsync(root);
                }
                else
                {
                    LogPreviewText = string.Empty;
                    LogUsageText = await BuildUsageTextAsync(root);
                }
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_CleanFilesFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_CleanFilesFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// 导出后清理目录：重新扫描取数 → 选择备份目录 → 确认 → 复制早于截止时间的文件到备份目录
        /// （保持相对结构，仅复制成功的文件删除源文件）→ 刷新用量。
        /// </summary>
        private async Task ExportAndCleanDirectoryAsync(bool isTestData)
        {
            string? root = isTestData ? TestDataPath : LogPath;
            double days = isTestData ? TestFileDays : LogDays;
            if (string.IsNullOrWhiteSpace(root))
            {
                _notification.Warning(LanguageManager.Instance["DM_DirNotExist"]);
                return;
            }

            // 选择备份目录（用户取消则中止）
            string? destination = SelectBackupFolder(LanguageManager.Instance["DM_SelectBackupFolderTitle"]);
            if (string.IsNullOrWhiteSpace(destination))
            {
                return;
            }

            // 备份目录位于待清理目录内部：复制件会被再次枚举，拒绝执行
            if (IsSubPathOf(destination, root))
            {
                _notification.Warning(LanguageManager.Instance["DM_BackupDirInsideSource"]);
                return;
            }

            IsBusy = true;
            try
            {
                DateTime cutoff = DateTime.Today.AddDays(-days);
                DirectoryUsageInfo usage = await _maintenanceService.ScanDirectoryAsync(root, cutoff);
                if (usage.MatchingCount == 0)
                {
                    _notification.Info(LanguageManager.Instance["DM_PreviewNothing"]);
                    return;
                }

                MessageBoxResult confirm = AppFramework.UI.Controls.AntMessageBox.Show(
                    string.Format(LanguageManager.Instance["DM_ConfirmExportCleanFilesFormat"], usage.MatchingCount, FormatSize(usage.MatchingBytes), destination),
                    LanguageManager.Instance["DM_ConfirmCleanTitle"],
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes)
                {
                    return;
                }

                DirectoryExportCleanResult result = await _maintenanceService.ExportAndCleanDirectoryAsync(root, cutoff, destination);
                string summary = string.Format(
                    LanguageManager.Instance["DM_ExportCleanFilesSuccessFormat"],
                    result.ExportedCount,
                    FormatSize(result.ExportedBytes),
                    destination,
                    result.DeletedCount,
                    result.SkippedCount);
                _notification.Success(summary);
                _logger.Info(summary, LogSource, category: LogCategory.Data);

                // 刷新对应目录的用量与预览
                if (isTestData)
                {
                    TestFilePreviewText = string.Empty;
                    TestDataUsageText = await BuildUsageTextAsync(root);
                }
                else
                {
                    LogPreviewText = string.Empty;
                    LogUsageText = await BuildUsageTextAsync(root);
                }
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>选择备份目录（FolderBrowserDialog；取消或异常返回 null）</summary>
        private string? SelectBackupFolder(string title)
        {
            try
            {
                System.Windows.Forms.FolderBrowserDialog dialog = new()
                {
                    Description = title,
                    ShowNewFolderButton = true,
                    SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                };
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                    ? dialog.SelectedPath
                    : null;
            }
            catch (Exception ex)
            {
                _notification.Warning(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_ExportCleanFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
                return null;
            }
        }

        /// <summary>
        /// 判断路径是否位于父目录内部（不含两者相同；忽略大小写，容错尾部分隔符）。
        /// 路径无法规范化时保守返回 true（拒绝继续操作）。
        /// </summary>
        private static bool IsSubPathOf(string path, string parent)
        {
            try
            {
                string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return fullPath.StartsWith(fullParent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return true;
            }
        }

        #endregion

        #region 配置与通用操作

        /// <summary>导出配置备份：将配置根目录整体打包为 zip</summary>
        private async Task ExportConfigAsync()
        {
            string? root = ConfigPath;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                _notification.Warning(LanguageManager.Instance["DM_DirNotExist"]);
                return;
            }

            Microsoft.Win32.SaveFileDialog dialog = new()
            {
                Title = LanguageManager.Instance["DM_ExportConfigButton"],
                Filter = "Zip (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                FileName = $"ConfigBackup_{DateTime.Now:yyyyMMdd_HHmmss}.zip",
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            IsBusy = true;
            try
            {
                string zipPath = dialog.FileName;
                await Task.Run(() => ZipFile.CreateFromDirectory(root, zipPath));
                _notification.Success(string.Format(LanguageManager.Instance["DM_ExportConfigSuccessFormat"], zipPath));
                _logger.Info(string.Format(LanguageManager.Instance["DM_ExportConfigSuccessFormat"], zipPath), LogSource, category: LogCategory.Data);
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_ExportConfigFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_ExportConfigFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>用资源管理器打开目录；目录不存在或打开失败时提示</summary>
        private void OpenDirectory(string? path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                {
                    _notification.Warning(LanguageManager.Instance["DM_DirNotExist"]);
                    return;
                }

                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["DM_OpenDirFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
                _notification.Warning(string.Format(LanguageManager.Instance["DM_OpenDirFailedFormat"], ex.Message));
            }
        }

        /// <summary>格式化字节数为可读文本（自动选择单位，保留两位小数）</summary>
        private static string FormatSize(long bytes)
        {
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            double value = bytes;
            int index = 0;
            while (value >= 1024 && index < units.Length - 1)
            {
                value /= 1024;
                index++;
            }
            return $"{value:0.##} {units[index]}";
        }

        #endregion

        #region 临时数据（Tab3）刷新与清理

        /// <summary>带加载圈的临时数据刷新：置 Saving→忙碌期枚举刷新→Success</summary>
        private async Task RefreshTempWithButtonStateAsync()
        {
            TempRefreshButtonState = SaveButtonState.Saving;
            IsBusy = true;
            try
            {
                await RefreshTempAsync();
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["DM_RefreshFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }

            TempRefreshButtonState = SaveButtonState.Success;
        }

        /// <summary>
        /// 枚举 Temp 一级子目录并刷新分类列表与合计（不管理 IsBusy，供 <see cref="RefreshAllAsync"/> 与
        /// 独立刷新命令复用；首次进入与刷新时回填）。
        /// </summary>
        private async Task RefreshTempAsync()
        {
            IReadOnlyList<TempCategoryInfo> categories = await _maintenanceService.EnumerateTempCategoriesAsync();

            // 退订旧行的勾选事件（集合即将重建），避免事件泄漏
            foreach (TempCategoryRow row in _tempRowSubscriptions)
            {
                row.PropertyChanged -= TempRow_PropertyChanged;
            }
            _tempRowSubscriptions.Clear();
            TempCategories.Clear();

            long totalBytes = 0;
            foreach (TempCategoryInfo category in categories)
            {
                TempCategoryRow row = new()
                {
                    Key = category.Key,
                    FullPath = category.FullPath,
                    CategoryName = LanguageManager.Instance.TryGet($"DM_TempCat_{category.Key}") ?? category.Key,
                    SizeText = FormatSize(category.TotalBytes),
                    FileCount = category.FileCount,
                    IsUpdaterOwned = category.IsUpdaterOwned,
                };
                row.PropertyChanged += TempRow_PropertyChanged;
                _tempRowSubscriptions.Add(row);
                TempCategories.Add(row);
                totalBytes += category.TotalBytes;
            }

            TempTotalSizeText = string.Format(LanguageManager.Instance["DM_TempTotalFormat"], categories.Count, FormatSize(totalBytes));
            RecomputeTempSelection();
        }

        /// <summary>分类行勾选变更：重算「至少勾选项」门禁</summary>
        private void TempRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TempCategoryRow.IsSelected))
            {
                RecomputeTempSelection();
            }
        }

        /// <summary>重算是否有至少一个分类被勾选</summary>
        private void RecomputeTempSelection()
        {
            bool any = false;
            foreach (TempCategoryRow row in TempCategories)
            {
                if (row.IsSelected)
                {
                    any = true;
                    break;
                }
            }
            HasAnyTempSelected = any;
        }

        /// <summary>
        /// 清理选中的临时分类：含更新器持有分类（UpdateStage / UpdateBackup）时先二次确认；
        /// 逐分类删除（占用文件跳过并计数），聚合结果提示后刷新列表。
        /// </summary>
        private async Task CleanTempAsync()
        {
            List<TempCategoryRow> selected = TempCategories.Where(row => row.IsSelected).ToList();
            if (selected.Count == 0)
            {
                _notification.Warning(LanguageManager.Instance["DM_SelectTempAtLeastOne"]);
                return;
            }

            // 更新器持有分类：执行前二次确认（可能影响正在进行的更新）
            List<TempCategoryRow> updaterOwned = selected.Where(row => row.IsUpdaterOwned).ToList();
            if (updaterOwned.Count > 0)
            {
                string names = string.Join("、", updaterOwned.Select(row => row.CategoryName));
                MessageBoxResult confirm = AppFramework.UI.Controls.AntMessageBox.Show(
                    string.Format(LanguageManager.Instance["DM_ConfirmCleanTempFormat"], names),
                    LanguageManager.Instance["DM_ConfirmCleanTitle"],
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            IsBusy = true;
            try
            {
                int deleted = 0;
                long freed = 0;
                int skipped = 0;
                foreach (TempCategoryRow row in selected)
                {
                    DirectoryCleanResult result = await _maintenanceService.CleanTempCategoryAsync(row.Key);
                    deleted += result.DeletedCount;
                    freed += result.FreedBytes;
                    skipped += result.SkippedCount;
                }

                if (deleted == 0 && freed == 0 && skipped == 0)
                {
                    _notification.Info(LanguageManager.Instance["DM_CleanTempNothing"]);
                }
                else
                {
                    string summary = string.Format(
                        LanguageManager.Instance["DM_CleanTempSuccessFormat"], deleted, FormatSize(freed), skipped);
                    _notification.Success(summary);
                    _logger.Info(summary, LogSource, category: LogCategory.Data);
                }

                await RefreshTempAsync();
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["DM_CleanFilesFailedFormat"], ex.Message));
                _logger.Error(string.Format(LanguageManager.Instance["DM_CleanFilesFailedFormat"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
            finally
            {
                IsBusy = false;
            }
        }

        #endregion
    }
}
