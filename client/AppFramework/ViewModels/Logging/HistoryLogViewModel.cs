using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.LogHelper.Query;
using AppFramework.Core.LogHelper.Service;
using AppFramework.Core.Share.ViewModels;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Logging
{
    /// <summary>
    /// 历史日志窗口的 ViewModel：筛选条件 → <see cref="ILogArchiveReader"/> 查询 → 分批灌入表格。
    /// <para>
    /// 线程模型：查询本身异步跑在后台（Core 侧全程 <c>ConfigureAwait(false)</c> + 逐行响应取消），
    /// 只有"写入 <see cref="Entries"/> 与属性"这一步经 <see cref="ViewModelBase.ExecuteOnUIThreadAsync"/> 回 UI 线程，
    /// 每批 <see cref="BatchSize"/> 条，避免两万条一次性入列把界面卡住。
    /// </para>
    /// <para>
    /// 取消语义：每次查询取消上一次（快速改条件连点不会堆积），旧查询的结果通过令牌与"是否仍是最新一次"双重校验后丢弃。
    /// </para>
    /// </summary>
    public sealed class HistoryLogViewModel : ViewModelBase
    {
        /// <summary>每批入列条数：够大以减少 Dispatcher 往返，够小以保持界面可响应</summary>
        private const int BatchSize = 200;

        private readonly ILogArchiveReader _reader;
        private readonly INotificationService _notification;

        private CancellationTokenSource? _queryCts;
        private IReadOnlyList<LogEntry> _lastEntries = [];
        private bool _suppressPresetSync;

        #region 筛选条件

        private LogRangePresetOption _selectedPreset = LogRangePresetOption.All[0];

        /// <summary>时间快捷项（下拉数据源）</summary>
        public IReadOnlyList<LogRangePresetOption> RangePresets => LogRangePresetOption.All;

        /// <summary>时间快捷项；选中快捷项会重算起止时间，手动改起止时间会切到「自定义」</summary>
        public LogRangePresetOption SelectedPreset
        {
            get => _selectedPreset;
            set
            {
                if (ReferenceEquals(_selectedPreset, value) || value is null)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _selectedPreset, value);
                ApplyPreset(value.Preset);
            }
        }

        private DateTime? _startTime;
        /// <summary>起始时间（含）</summary>
        public DateTime? StartTime
        {
            get => _startTime;
            set
            {
                this.RaiseAndSetIfChanged(ref _startTime, value);
                SyncPresetFromRange();
            }
        }

        private DateTime? _endTime;
        /// <summary>结束时间（含）</summary>
        public DateTime? EndTime
        {
            get => _endTime;
            set
            {
                this.RaiseAndSetIfChanged(ref _endTime, value);
                SyncPresetFromRange();
            }
        }

        private string _keyword = string.Empty;
        /// <summary>关键词（匹配内容 / 来源 / 异常文本，不区分大小写）</summary>
        public string Keyword
        {
            get => _keyword;
            set => this.RaiseAndSetIfChanged(ref _keyword, value ?? string.Empty);
        }

        // 级别与分类的默认态一律为「全不选」：筛选契约是「集合为空即不限」（见 LogQueryFilter.Levels/Categories），
        // 所以全不选 = 不过滤，与旧默认“先全选再取消不看的”等价，但按需筛选时只需点想要的那一个，
        // 不用先把已选中的一排取消。Reset（恢复默认）同样回到全不选。

        private bool _showVerbose;
        /// <summary>是否包含详细（Verbose）级别</summary>
        public bool ShowVerbose
        {
            get => _showVerbose;
            set => this.RaiseAndSetIfChanged(ref _showVerbose, value);
        }

        private bool _showDebug;
        /// <summary>是否包含调试（Debug）级别</summary>
        public bool ShowDebug
        {
            get => _showDebug;
            set => this.RaiseAndSetIfChanged(ref _showDebug, value);
        }

        private bool _showInformation;
        /// <summary>是否包含信息（Information）级别</summary>
        public bool ShowInformation
        {
            get => _showInformation;
            set => this.RaiseAndSetIfChanged(ref _showInformation, value);
        }

        private bool _showWarning;
        /// <summary>是否包含警告（Warning）级别</summary>
        public bool ShowWarning
        {
            get => _showWarning;
            set => this.RaiseAndSetIfChanged(ref _showWarning, value);
        }

        private bool _showError;
        /// <summary>是否包含错误（Error）级别</summary>
        public bool ShowError
        {
            get => _showError;
            set => this.RaiseAndSetIfChanged(ref _showError, value);
        }

        private bool _showFatal;
        /// <summary>是否包含致命（Fatal）级别</summary>
        public bool ShowFatal
        {
            get => _showFatal;
            set => this.RaiseAndSetIfChanged(ref _showFatal, value);
        }

        private bool _showSystem;
        /// <summary>是否包含系统（System）分类</summary>
        public bool ShowSystem
        {
            get => _showSystem;
            set => this.RaiseAndSetIfChanged(ref _showSystem, value);
        }

        private bool _showUserAction;
        /// <summary>是否包含用户操作（UserAction）分类</summary>
        public bool ShowUserAction
        {
            get => _showUserAction;
            set => this.RaiseAndSetIfChanged(ref _showUserAction, value);
        }

        private bool _showConfig;
        /// <summary>是否包含配置变更（Config）分类</summary>
        public bool ShowConfig
        {
            get => _showConfig;
            set => this.RaiseAndSetIfChanged(ref _showConfig, value);
        }

        private bool _showExternal;
        /// <summary>是否包含外部交互（External）分类</summary>
        public bool ShowExternal
        {
            get => _showExternal;
            set => this.RaiseAndSetIfChanged(ref _showExternal, value);
        }

        private bool _showDevice;
        /// <summary>是否包含设备硬件（Device）分类</summary>
        public bool ShowDevice
        {
            get => _showDevice;
            set => this.RaiseAndSetIfChanged(ref _showDevice, value);
        }

        private bool _showTest;
        /// <summary>是否包含测试执行（Test）分类</summary>
        public bool ShowTest
        {
            get => _showTest;
            set => this.RaiseAndSetIfChanged(ref _showTest, value);
        }

        private bool _showData;
        /// <summary>是否包含数据档案（Data）分类</summary>
        public bool ShowData
        {
            get => _showData;
            set => this.RaiseAndSetIfChanged(ref _showData, value);
        }

        private bool _showSecurity;
        /// <summary>是否包含安全账号（Security）分类</summary>
        public bool ShowSecurity
        {
            get => _showSecurity;
            set => this.RaiseAndSetIfChanged(ref _showSecurity, value);
        }

        #endregion

        #region 查询结果

        /// <summary>结果行（分批追加，虚拟化表格据此渲染）</summary>
        public ObservableCollection<LogEntryRow> Entries { get; } = [];

        private LogEntryRow? _selectedEntry;
        /// <summary>当前选中行（决定详情区内容）</summary>
        public LogEntryRow? SelectedEntry
        {
            get => _selectedEntry;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedEntry, value);
                this.RaisePropertyChanged(nameof(HasSelection));
            }
        }

        /// <summary>是否有选中行</summary>
        public bool HasSelection => _selectedEntry is not null;

        private string _summaryText = string.Empty;
        /// <summary>汇总文案（命中 / 错误 / 警告 / 扫描文件 / 用时）</summary>
        public string SummaryText
        {
            get => _summaryText;
            private set => this.RaiseAndSetIfChanged(ref _summaryText, value);
        }

        private bool _hasTruncatedTip;
        /// <summary>是否显示「结果被上限截断」提示</summary>
        public bool HasTruncatedTip
        {
            get => _hasTruncatedTip;
            private set => this.RaiseAndSetIfChanged(ref _hasTruncatedTip, value);
        }

        private string _truncatedTip = string.Empty;
        /// <summary>截断提示文案</summary>
        public string TruncatedTip
        {
            get => _truncatedTip;
            private set => this.RaiseAndSetIfChanged(ref _truncatedTip, value);
        }

        private bool _isBusy;
        /// <summary>是否正在查询</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isBusy, value);
                this.RaisePropertyChanged(nameof(IsIdle));
                this.RaisePropertyChanged(nameof(IsEmpty));
            }
        }

        /// <summary>是否空闲（控件的 !IsBusy 绑定，避免在 XAML 里写取反转换器）</summary>
        public bool IsIdle => !_isBusy;

        /// <summary>是否无结果（空闲且一行都没有 → 显示空态提示）</summary>
        public bool IsEmpty => !_isBusy && Entries.Count == 0;

        #endregion

        #region 命令

        /// <summary>执行查询（再次执行会取消上一次）</summary>
        public ReactiveCommand<RxVoid, RxVoid> QueryCommand { get; }

        /// <summary>恢复默认条件并重新查询</summary>
        public ReactiveCommand<RxVoid, RxVoid> ResetCommand { get; }

        /// <summary>导出当前结果</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportCommand { get; }

        /// <summary>打开日志目录</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenLogDirectoryCommand { get; }

        /// <summary>复制选中行</summary>
        public ReactiveCommand<RxVoid, RxVoid> CopySelectedCommand { get; }

        #endregion

        public HistoryLogViewModel(ILogArchiveReader reader, INotificationService notification)
        {
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
            _notification = notification ?? throw new ArgumentNullException(nameof(notification));

            ApplyPreset(LogRangePreset.Today);

            QueryCommand = ReactiveCommand.CreateFromTask(QueryAsync);
            ResetCommand = ReactiveCommand.Create(() => { Reset(); _ = QueryAsync(); });
            ExportCommand = ReactiveCommand.CreateFromTask(ExportAsync);
            OpenLogDirectoryCommand = ReactiveCommand.Create(OpenLogDirectory);
            CopySelectedCommand = ReactiveCommand.Create(CopySelected, this.WhenAnyValue(x => x.HasSelection));

            // 语言切换：结果行的级别/分类文本按新语言重算（行数可能上万，只抬属性不重建行）
            LanguageChanged.Subscribe(_ =>
            {
                foreach (LogEntryRow row in Entries)
                {
                    row.RefreshLocalization();
                }
            });
        }

        /// <summary>
        /// 窗口打开时跑一次默认查询（今天），避免首屏是一片空白
        /// </summary>
        public void LoadInitial()
        {
            // IsBusy 是查询真在跑的唯一标志（查询期间被新查询顶掉时仍为 true）
            if (!IsBusy)
            {
                QueryCommand.Execute().Subscribe();
            }
        }

        #region 时间区间

        private void ApplyPreset(LogRangePreset preset)
        {
            DateTime now = DateTime.Now;
            (DateTime start, DateTime end) = preset switch
            {
                LogRangePreset.Today => (now.Date, now),
                LogRangePreset.Last3Days => (now.Date.AddDays(-2), now),
                LogRangePreset.Last7Days => (now.Date.AddDays(-6), now),
                LogRangePreset.Last30Days => (now.Date.AddDays(-29), now),
                _ => (StartTime ?? now.Date, EndTime ?? now)
            };

            _suppressPresetSync = true;
            try
            {
                StartTime = start;
                EndTime = end;
            }
            finally
            {
                _suppressPresetSync = false;
            }
        }

        /// <summary>手动改起止时间后把快捷项切到「自定义」，避免快捷项与时间框互相矛盾</summary>
        private void SyncPresetFromRange()
        {
            if (_suppressPresetSync || _selectedPreset.Preset == LogRangePreset.Custom)
            {
                return;
            }

            LogRangePresetOption custom = LogRangePresetOption.All.First(o => o.Preset == LogRangePreset.Custom);
            this.RaiseAndSetIfChanged(ref _selectedPreset, custom, nameof(SelectedPreset));
        }

        #endregion

        #region 查询

        private LogQueryFilter BuildFilter()
        {
            List<LogLevel> levels = [];
            if (ShowVerbose) { levels.Add(LogLevel.Verbose); }
            if (ShowDebug) { levels.Add(LogLevel.Debug); }
            if (ShowInformation) { levels.Add(LogLevel.Information); }
            if (ShowWarning) { levels.Add(LogLevel.Warning); }
            if (ShowError) { levels.Add(LogLevel.Error); }
            if (ShowFatal) { levels.Add(LogLevel.Fatal); }

            List<LogCategory> categories = [];
            if (ShowSystem) { categories.Add(LogCategory.System); }
            if (ShowUserAction) { categories.Add(LogCategory.UserAction); }
            if (ShowConfig) { categories.Add(LogCategory.Config); }
            if (ShowExternal) { categories.Add(LogCategory.External); }
            if (ShowDevice) { categories.Add(LogCategory.Device); }
            if (ShowTest) { categories.Add(LogCategory.Test); }
            if (ShowData) { categories.Add(LogCategory.Data); }
            if (ShowSecurity) { categories.Add(LogCategory.Security); }

            DateTime now = DateTime.Now;
            return new LogQueryFilter
            {
                Start = StartTime ?? now.Date,
                End = EndTime ?? now,
                Levels = levels,
                Categories = categories,
                Keyword = Keyword
            };
        }

        private async Task QueryAsync()
        {
            CancellationTokenSource cts = new();
            CancellationTokenSource? previous = Interlocked.Exchange(ref _queryCts, cts);
            if (previous is not null)
            {
                // 新查询作废旧查询：旧查询在下一个检查点抛 OperationCanceledException 自行退出
                await previous.CancelAsync().ConfigureAwait(false);
                previous.Dispose();
            }

            CancellationToken token = cts.Token;
            LogQueryFilter filter = BuildFilter();

            try
            {
                await ExecuteOnUIThreadAsync(() =>
                {
                    IsBusy = true;
                    Entries.Clear();
                    SelectedEntry = null;
                    _lastEntries = [];
                    SummaryText = LanguageManager.Instance["LOG_Querying"];
                    HasTruncatedTip = false;
                    TruncatedTip = string.Empty;
                }).ConfigureAwait(false);

                LogQueryResult result = await _reader.QueryAsync(filter, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                await AppendBatchesAsync(result.Entries, token).ConfigureAwait(false);

                await ExecuteOnUIThreadAsync(() =>
                {
                    _lastEntries = result.Entries;
                    SummaryText = string.Format(
                        LanguageManager.Instance["LOG_Summary"],
                        result.Entries.Count,
                        result.ErrorCount,
                        result.WarningCount,
                        result.FilesScanned,
                        (int)result.Elapsed.TotalMilliseconds);
                    TruncatedTip = result.Truncated
                        ? string.Format(LanguageManager.Instance["LOG_Truncated"], filter.EffectiveMaxEntries)
                        : string.Empty;
                    HasTruncatedTip = result.Truncated;
                    IsBusy = false;
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 被更新的查询取代：什么都不做，界面状态交给新查询
            }
            catch (Exception ex)
            {
                AppLogger.Error($"查询历史日志失败：{ex.Message}", ex, nameof(HistoryLogViewModel), category: LogCategory.Data);
                await ExecuteOnUIThreadAsync(() =>
                {
                    SummaryText = string.Empty;
                    IsBusy = false;
                    _notification.Error(string.Format(LanguageManager.Instance["LOG_QueryFailed"], ex.Message));
                }).ConfigureAwait(false);
            }
            finally
            {
                // 只有仍是最新一次查询时才回收令牌，避免把后来者的令牌清掉
                if (ReferenceEquals(Interlocked.CompareExchange(ref _queryCts, null, cts), cts))
                {
                    cts.Dispose();
                }
            }
        }

        private async Task AppendBatchesAsync(IReadOnlyList<LogEntry> entries, CancellationToken token)
        {
            for (int offset = 0; offset < entries.Count; offset += BatchSize)
            {
                token.ThrowIfCancellationRequested();

                int start = offset;
                int count = Math.Min(BatchSize, entries.Count - start);
                await ExecuteOnUIThreadAsync(() =>
                {
                    for (int i = start; i < start + count; i++)
                    {
                        Entries.Add(new LogEntryRow(entries[i]));
                    }
                }).ConfigureAwait(false);
            }
        }

        #endregion

        #region 其它命令

        private void Reset()
        {
            Keyword = string.Empty;
            ShowVerbose = false;
            ShowDebug = false;
            ShowInformation = false;
            ShowWarning = false;
            ShowError = false;
            ShowFatal = false;
            ShowSystem = false;
            ShowUserAction = false;
            ShowConfig = false;
            ShowExternal = false;
            ShowDevice = false;
            ShowTest = false;
            ShowData = false;
            ShowSecurity = false;
            SelectedPreset = LogRangePresetOption.All[0];
            ApplyPreset(LogRangePreset.Today);
        }

        private async Task ExportAsync()
        {
            if (_lastEntries.Count == 0)
            {
                _notification.Warning(LanguageManager.Instance["LOG_ExportEmpty"]);
                return;
            }

            Microsoft.Win32.SaveFileDialog dialog = new()
            {
                Filter = LanguageManager.Instance["LOG_ExportFilter"],
                FileName = $"Log_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
                DefaultExt = ".csv"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                bool csv = Path.GetExtension(dialog.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase);
                string content = csv
                    ? LogEntryFormatter.BuildCsv(_lastEntries)
                    : LogEntryFormatter.BuildText(_lastEntries);
                await File.WriteAllTextAsync(dialog.FileName, content).ConfigureAwait(false);

                AppLogger.Info($"历史日志已导出：{dialog.FileName}（{_lastEntries.Count} 条）", nameof(HistoryLogViewModel), category: LogCategory.Data);
                await ExecuteOnUIThreadAsync(() =>
                    _notification.Success(string.Format(LanguageManager.Instance["LOG_ExportSucceeded"], dialog.FileName)))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"导出历史日志失败：{ex.Message}", ex, nameof(HistoryLogViewModel), category: LogCategory.Data);
                await ExecuteOnUIThreadAsync(() =>
                    _notification.Error(string.Format(LanguageManager.Instance["LOG_ExportLogFailed"], ex.Message)))
                    .ConfigureAwait(false);
            }
        }

        private void OpenLogDirectory()
        {
            try
            {
                string directory = _reader.LogRootDirectory;
                if (!Directory.Exists(directory))
                {
                    _notification.Warning(LanguageManager.Instance["MW_LogDirectoryNotExistText"]);
                    return;
                }

                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLogger.Error($"打开日志目录失败：{ex.Message}", ex, nameof(HistoryLogViewModel), category: LogCategory.UserAction);
                _notification.Error($"{LanguageManager.Instance["MW_OpenLogDirectoryFailedText"]}：{ex.Message}");
            }
        }

        private void CopySelected()
        {
            if (SelectedEntry is not { } entry)
            {
                return;
            }

            try
            {
                string text = entry.HasException
                    ? $"{entry.TimeToolTip} [{entry.LevelText}] [{entry.CategoryText}] {entry.Message}{Environment.NewLine}{entry.ExceptionText}"
                    : $"{entry.TimeToolTip} [{entry.LevelText}] [{entry.CategoryText}] {entry.Message}";
                System.Windows.Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"复制日志失败：{ex.Message}", ex, nameof(HistoryLogViewModel), category: LogCategory.UserAction);
            }
        }

        #endregion
    }
}
