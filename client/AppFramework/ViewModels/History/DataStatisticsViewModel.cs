using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Themes;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Module;
using AppFramework.Service.Statistics;
using AppFramework.Service.Statistics.Models;
using AppFramework.UI.Notifications;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI;
using ReactiveUI.Primitives;
using SkiaSharp;

namespace AppFramework.ViewModels.History
{
    /// <summary>
    /// 数据统计页面 ViewModel。
    /// 计数统计（自统计开始时间以来）与近 7 天每日统计均包含白班/夜班/合计三个桶；
    /// 系统启动自动查询一次数据，测试结束由统计服务增量更新并经事件推送刷新。
    /// </summary>
    public class DataStatisticsViewModel : ViewModelBase
    {
        private const string LogSource = "Statistics";

        private readonly IStatisticsService _statisticsService;
        private readonly IAppLogger _logger;
        private readonly IThemeManager _themeManager;
        private readonly INotificationService _notification;
        private readonly ITestModuleRegistry? _moduleRegistry;

        // 重置计数器按钮权限（响应式，随登录状态自动更新）
        private readonly ObservableAsPropertyHelper<bool> _canResetCounter;
        /// <summary>重置计数器按钮可用性</summary>
        public bool CanResetCounter => _canResetCounter.Value;

        // 保存班次按钮权限（复用 SaveButton，响应式，随登录状态自动更新）
        private readonly ObservableAsPropertyHelper<bool> _canSaveShift;
        /// <summary>保存班次按钮可用性</summary>
        public bool CanSaveShift => _canSaveShift.Value;

        public DataStatisticsViewModel(IStatisticsService statisticsService, IAppLogger logger, IPermissionService permissionService, IThemeManager themeManager, INotificationService notification, ITestModuleRegistry? moduleRegistry = null)
        {
            _statisticsService = statisticsService ?? throw new ArgumentNullException(nameof(statisticsService));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _themeManager = themeManager;
            _notification = notification;
            _moduleRegistry = moduleRegistry;

            // 按钮权限（响应式，随登录状态自动更新）
            _canResetCounter = permissionService.ObservePermission(PermissionType.ResetCounter)
                .ToProperty(this, x => x.CanResetCounter);
            _canSaveShift = permissionService.ObservePermission(PermissionType.SaveButton)
                .ToProperty(this, x => x.CanSaveShift);

            ResetCounterCommand = ReactiveCommand.Create(ResetCounter);
            SaveShiftCommand = ReactiveCommand.Create(SaveShift);

            _statisticsService.StatisticsChanged += OnStatisticsChanged;

            // 主题切换时重算图表配色（LiveCharts 默认画刷不随 HandyControl 主题联动）
            _themeManager.ThemeChanged += OnThemeChanged;
            // 语言切换时刷新测试类型显示名与图表图例
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;

            // 先按当前明暗主题切换 LiveCharts 全局主题（图表背景/坐标轴默认色随之翻转），再建图
            ApplyLiveChartsTheme();
            LoadShiftEditors();
            RefreshFromSnapshot();

            // 兜底初始化（幂等；系统启动时已自动查询一次）
            _ = _statisticsService.InitializeAsync();
        }

        #region 计数统计（自统计开始时间以来）

        private string _counterStartText = string.Empty;

        /// <summary>统计开始时间显示文本（未重置过显示"全部历史"）</summary>
        public string CounterStartText
        {
            get => _counterStartText;
            private set => this.RaiseAndSetIfChanged(ref _counterStartText, value);
        }

        private StatsBucket _counterWhite = StatsBucket.Empty;

        /// <summary>计数统计——白班</summary>
        public StatsBucket CounterWhite
        {
            get => _counterWhite;
            private set => this.RaiseAndSetIfChanged(ref _counterWhite, value);
        }

        private StatsBucket _counterNight = StatsBucket.Empty;

        /// <summary>计数统计——夜班</summary>
        public StatsBucket CounterNight
        {
            get => _counterNight;
            private set => this.RaiseAndSetIfChanged(ref _counterNight, value);
        }

        private StatsBucket _counterAll = StatsBucket.Empty;

        /// <summary>计数统计——合计</summary>
        public StatsBucket CounterAll
        {
            get => _counterAll;
            private set => this.RaiseAndSetIfChanged(ref _counterAll, value);
        }

        #endregion

        #region 近 7 天每日统计

        /// <summary>近 7 天每日统计（顺序：今天 → 6 天前）</summary>
        public ObservableCollection<DailyStatistics> DailyRows { get; } = [];

        #endregion

        #region 按测试类型统计

        /// <summary>按模块（测试类型）维度的统计集合（显示名已本地化）</summary>
        public ObservableCollection<ModuleStatisticsRow> ModuleStatistics { get; } = [];

        #endregion

        #region 图表投影（LiveCharts）

        private ISeries[] _dailySeries = [];

        /// <summary>每日柱线混合图系列（白班/夜班柱 + 总量线）</summary>
        public ISeries[] DailySeries
        {
            get => _dailySeries;
            private set => this.RaiseAndSetIfChanged(ref _dailySeries, value);
        }

        private Axis[] _dailyXAxes = [];

        /// <summary>每日图 X 轴（标签 = 日期）</summary>
        public Axis[] DailyXAxes
        {
            get => _dailyXAxes;
            private set => this.RaiseAndSetIfChanged(ref _dailyXAxes, value);
        }

        private Axis[] _dailyYAxes = [new Axis()];

        /// <summary>每日图 Y 轴</summary>
        public Axis[] DailyYAxes
        {
            get => _dailyYAxes;
            private set => this.RaiseAndSetIfChanged(ref _dailyYAxes, value);
        }

        private ISeries[] _okNgSeries = [];

        /// <summary>OK/NG/N-A 占比饼图系列</summary>
        public ISeries[] OkNgSeries
        {
            get => _okNgSeries;
            private set => this.RaiseAndSetIfChanged(ref _okNgSeries, value);
        }

        private SolidColorPaint? _legendTextPaint;

        /// <summary>图例文字画笔（随明暗主题重算）</summary>
        public SolidColorPaint? LegendTextPaint
        {
            get => _legendTextPaint;
            private set => this.RaiseAndSetIfChanged(ref _legendTextPaint, value);
        }

        private SolidColorPaint? _tooltipTextPaint;

        /// <summary>提示框文字画笔（随明暗主题重算）</summary>
        public SolidColorPaint? TooltipTextPaint
        {
            get => _tooltipTextPaint;
            private set => this.RaiseAndSetIfChanged(ref _tooltipTextPaint, value);
        }

        private SolidColorPaint? _legendBackgroundPaint;

        /// <summary>图例背景画笔（默认深色不随主题，现取自主题浮层色）</summary>
        public SolidColorPaint? LegendBackgroundPaint
        {
            get => _legendBackgroundPaint;
            private set => this.RaiseAndSetIfChanged(ref _legendBackgroundPaint, value);
        }

        private SolidColorPaint? _tooltipBackgroundPaint;

        /// <summary>提示框背景画笔（默认深色不随主题，现取自主题浮层色）</summary>
        public SolidColorPaint? TooltipBackgroundPaint
        {
            get => _tooltipBackgroundPaint;
            private set => this.RaiseAndSetIfChanged(ref _tooltipBackgroundPaint, value);
        }

        /// <summary>合计 NG 率文本（KPI 卡片用；1 - 良率）</summary>
        public string NgRateText => CounterAll.Total == 0
            ? "-"
            : ((1d - CounterAll.YieldRate) * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";

        /// <summary>用主题画刷资源取色（缺失回退语义默认色），转 SKColor 供 LiveCharts 使用</summary>
        private static SolidColorPaint ThemePaint(string brushKey, SKColor fallback)
            => new(GetThemeColor(brushKey, fallback));

        private static SKColor GetThemeColor(string brushKey, SKColor fallback)
        {
            if (System.Windows.Application.Current.TryFindResource(brushKey) is System.Windows.Media.SolidColorBrush brush)
            {
                System.Windows.Media.Color c = brush.Color;
                return new SKColor(c.R, c.G, c.B, c.A);
            }

            return fallback;
        }

        /// <summary>根据当前数据与主题重建图表系列（UI 线程调用）。</summary>
        private void RebuildCharts()
        {
            string[] labels = DailyRows.Select(d => d.DateText).ToArray();

            DailyXAxes = [new Axis
            {
                Labels = labels,
                LabelsRotation = 0,
                LabelsPaint = ThemePaint("SecondaryTextBrush", new SKColor(130, 130, 130)),
                SeparatorsPaint = ThemePaint("BorderBrush", new SKColor(220, 220, 220))
            }];
            DailyYAxes = [new Axis
            {
                MinLimit = 0,
                LabelsPaint = ThemePaint("SecondaryTextBrush", new SKColor(130, 130, 130)),
                SeparatorsPaint = ThemePaint("BorderBrush", new SKColor(220, 220, 220))
            }];

            DailySeries =
            [
                new ColumnSeries<int>
                {
                    Name = Tr("DSV_ShiftWhite", "白班"),
                    Values = DailyRows.Select(d => d.White.Total).ToArray(),
                    Fill = ThemePaint("PrimaryBrush", new SKColor(64, 158, 255))
                },
                new ColumnSeries<int>
                {
                    Name = Tr("DSV_ShiftNight", "夜班"),
                    Values = DailyRows.Select(d => d.Night.Total).ToArray(),
                    Fill = ThemePaint("InfoBrush", new SKColor(144, 147, 153))
                },
                new LineSeries<int>
                {
                    Name = Tr("DSV_Total", "总量"),
                    Values = DailyRows.Select(d => d.All.Total).ToArray(),
                    Stroke = ThemePaint("WarningBrush", new SKColor(230, 162, 60)),
                    Fill = null,
                    GeometryStroke = ThemePaint("WarningBrush", new SKColor(230, 162, 60)),
                    GeometrySize = 6,
                    LineSmoothness = 0.3
                }
            ];

            OkNgSeries =
            [
                new PieSeries<int>
                {
                    Name = Tr("DSV_Ok", "良品"),
                    Values = [CounterAll.OkCount],
                    Fill = ThemePaint("SuccessBrush", new SKColor(103, 194, 58)),
                    InnerRadius = 45
                },
                new PieSeries<int>
                {
                    Name = Tr("DSV_Ng", "不良品"),
                    Values = [CounterAll.NgCount],
                    Fill = ThemePaint("DangerBrush", new SKColor(245, 108, 108)),
                    InnerRadius = 45
                },
                new PieSeries<int>
                {
                    Name = Tr("DSV_Na", "未判定"),
                    Values = [CounterAll.NaCount],
                    Fill = ThemePaint("BorderBrush", new SKColor(220, 220, 220)),
                    InnerRadius = 45
                }
            ];

            // 图例/提示框文字取自主题文本画刷，背景取自主题浮层画刷，保证暗色主题下可读
            LegendTextPaint = ThemePaint("PrimaryTextBrush", new SKColor(0, 0, 0));
            TooltipTextPaint = ThemePaint("PrimaryTextBrush", new SKColor(0, 0, 0));
            LegendBackgroundPaint = ThemePaint("ElevatedBrush", new SKColor(255, 255, 255));
            TooltipBackgroundPaint = ThemePaint("ElevatedBrush", new SKColor(255, 255, 255));
        }

        /// <summary>取本地化文本（缺失回退 fallback）。</summary>
        private static string Tr(string key, string fallback)
        {
            string? v = LanguageManager.Instance[key];
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        private void OnThemeChanged()
        {
            ExecuteOnUIThread(() =>
            {
                // 全局主题负责图表背景/坐标轴；显式画笔负责图例/提示框文字（全局主题不覆盖这两处），
                // 随后 RebuildCharts 重新赋值 Series/Axes 以强制图表重绘（LiveCharts 切换主题不会自动重绘）。
                ApplyLiveChartsTheme();
                RebuildCharts();
            });
        }

        /// <summary>
        /// 依据当前明暗主题切换 LiveCharts 全局主题：深色皮肤（Dark/DeepDark）用 AddDarkTheme，否则 AddLightTheme。
        /// 全局主题只翻转图表背景与坐标轴默认色；图例/提示框文字仍由 RebuildCharts 显式画笔控制。
        /// </summary>
        private void ApplyLiveChartsTheme()
        {
            string themeName = _themeManager.NowThemeModel.ThemeType.ToString();
            // 深色变体命名均以 "Dark" 结尾（BlueDark / BlueDeepDark），其余为浅色
            bool dark = themeName.EndsWith("Dark", StringComparison.Ordinal);

            LiveCharts.Configure(config =>
            {
                if (dark)
                {
                    config.AddDarkTheme();
                }
                else
                {
                    config.AddLightTheme();
                }
            });
        }

        #endregion

        #region 白夜班时间段设置

        private DateTime? _whiteShiftStartTime;

        /// <summary>白班开始时间（编辑用，保存后生效）</summary>
        public DateTime? WhiteShiftStartTime
        {
            get => _whiteShiftStartTime;
            set => this.RaiseAndSetIfChanged(ref _whiteShiftStartTime, value);
        }

        private DateTime? _whiteShiftEndTime;

        /// <summary>白班结束时间（编辑用，保存后生效）</summary>
        public DateTime? WhiteShiftEndTime
        {
            get => _whiteShiftEndTime;
            set => this.RaiseAndSetIfChanged(ref _whiteShiftEndTime, value);
        }

        private DateTime? _nightShiftStartTime;

        /// <summary>夜班开始时间（编辑用，保存后生效）</summary>
        public DateTime? NightShiftStartTime
        {
            get => _nightShiftStartTime;
            set => this.RaiseAndSetIfChanged(ref _nightShiftStartTime, value);
        }

        private DateTime? _nightShiftEndTime;

        /// <summary>夜班结束时间（编辑用，保存后生效；小于开始时间表示跨天）</summary>
        public DateTime? NightShiftEndTime
        {
            get => _nightShiftEndTime;
            set => this.RaiseAndSetIfChanged(ref _nightShiftEndTime, value);
        }

        #endregion

        #region 命令

        /// <summary>重置计数命令（统计开始时间设为当前时刻，计数器从该时间重新统计）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ResetCounterCommand { get; }

        /// <summary>保存白夜班时间段命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> SaveShiftCommand { get; }

        private void ResetCounter()
        {
            MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                LanguageManager.Instance["DSV_ResetCounterConfirm"],
                LanguageManager.Instance["DSV_ResetCounterButton"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes)
            {
                return;
            }

            _statisticsService.ResetCounter();
            _notification.Info(LanguageManager.Instance["DSV_ResetCounterDone"]);
        }

        private void SaveShift()
        {
            if (WhiteShiftStartTime is not DateTime whiteStart
                || WhiteShiftEndTime is not DateTime whiteEnd
                || NightShiftStartTime is not DateTime nightStart
                || NightShiftEndTime is not DateTime nightEnd
                || whiteStart.TimeOfDay == whiteEnd.TimeOfDay
                || nightStart.TimeOfDay == nightEnd.TimeOfDay)
            {
                _notification.Warning(LanguageManager.Instance["DSV_ShiftInvalid"]);
                return;
            }

            _statisticsService.UpdateShift(new StatisticsShiftSetting
            {
                WhiteStart = whiteStart.TimeOfDay,
                WhiteEnd = whiteEnd.TimeOfDay,
                NightStart = nightStart.TimeOfDay,
                NightEnd = nightEnd.TimeOfDay
            });
            _notification.Info(LanguageManager.Instance["DSV_ShiftSaved"]);
        }

        #endregion

        #region 数据刷新

        /// <summary>统计服务推送（可能在线程池线程）→ 切 UI 线程刷新显示</summary>
        private void OnStatisticsChanged(object? sender, EventArgs e)
        {
            ExecuteOnUIThread(RefreshFromSnapshot);
        }

        private void RefreshFromSnapshot()
        {
            try
            {
                StatisticsSnapshot snapshot = _statisticsService.GetSnapshot();
                CounterStartText = snapshot.CounterStartTime.HasValue
                    ? snapshot.CounterStartTime.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)
                    : LanguageManager.Instance["DSV_AllHistory"];
                CounterWhite = snapshot.CounterWhite;
                CounterNight = snapshot.CounterNight;
                CounterAll = snapshot.CounterAll;

                DailyRows.Clear();
                foreach (DailyStatistics day in snapshot.Days)
                {
                    DailyRows.Add(day);
                }

                // 刷新按模块统计
                ModuleStatistics.Clear();
                IReadOnlyDictionary<string, ModuleStatisticsSnapshot> moduleStats = _statisticsService.GetModuleStatistics();
                foreach (ModuleStatisticsSnapshot moduleSnapshot in moduleStats.Values.OrderByDescending(m => m.Total))
                {
                    ModuleStatistics.Add(new ModuleStatisticsRow(
                        moduleSnapshot,
                        _moduleRegistry?.Get(moduleSnapshot.ModuleId)?.DisplayNameKey));
                }

                RebuildCharts();
                this.RaisePropertyChanged(nameof(NgRateText));
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["DSV_RefreshFailed"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
        }

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "item[]")
            {
                return;
            }

            ExecuteOnUIThread(() =>
            {
                foreach (ModuleStatisticsRow row in ModuleStatistics)
                {
                    row.RefreshLocalization();
                }

                RebuildCharts();
            });
        }

        /// <summary>用当前班次设置初始化时间编辑框</summary>
        private void LoadShiftEditors()
        {
            StatisticsShiftSetting shift = _statisticsService.GetShift();
            WhiteShiftStartTime = DateTime.Today.Add(shift.WhiteStart);
            WhiteShiftEndTime = DateTime.Today.Add(shift.WhiteEnd);
            NightShiftStartTime = DateTime.Today.Add(shift.NightStart);
            NightShiftEndTime = DateTime.Today.Add(shift.NightEnd);
        }

        #endregion
    }

    /// <summary>数据统计页的按测试类型统计行：快照计数 + 随语言切换刷新的本地化显示名</summary>
    public sealed class ModuleStatisticsRow : INotifyPropertyChanged
    {
        private readonly ModuleStatisticsSnapshot _snapshot;
        private readonly string? _displayNameKey;

        public ModuleStatisticsRow(ModuleStatisticsSnapshot snapshot, string? displayNameKey)
        {
            _snapshot = snapshot;
            _displayNameKey = displayNameKey;
        }

        public string ModuleId => _snapshot.ModuleId;

        public string DisplayName => ResolveDisplayName();

        public int OkCount => _snapshot.OkCount;

        public int NgCount => _snapshot.NgCount;

        public int NaCount => _snapshot.NaCount;

        public int Total => _snapshot.Total;

        public string YieldText => _snapshot.YieldText;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void RefreshLocalization() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));

        private string ResolveDisplayName()
        {
            if (!string.IsNullOrEmpty(_displayNameKey))
            {
                string? localized = LanguageManager.Instance[_displayNameKey];
                if (!string.IsNullOrEmpty(localized))
                {
                    return localized;
                }
            }

            return _snapshot.ModuleId;
        }
    }
}