// ============================================================================
//  文件：ServoPressStationViewModel.cs
//  说明：伺服压机模块自定义工位主页 ViewModel。
//        布局（见 ServoPressStationView）：
//          · 顶栏：工位名 / 状态徽标 / 档案下拉 / 条码输入 / 总结果色块 / 已用时间；
//          · 中部左：步序列表（序号/名称/模式/目标/实测/结果）；
//            中部右：实时压力-位移曲线（ScottPlotChartControl，原始点由采样器持有）；
//          · 底部：关键结果项（伺服状态[合并使能]/当前步/实时压力/当前位置/实时速度/
//            最大压力及位置/终点压力及位置/故障码）——全部取自 PLC 实时快照，**不读数据链**；
//          · 快捷操作条：只留「报警清除」「复位回原」两个触摸大按钮；伺服使能/手自动
//            切换/正负点动/零点标定/零漂校正/单步触发等手动能力全部迁至设备调试页
//            （ServoPressDeviceDebugPanelView），主页不再暴露（语义方法同走压机传输网关）。
//        行为：状态机 StateChanged 按 GetPhase 分流；完成阶段刷新总结果并触发
//        持久化保存链路（DB 总保存 → 落库成功后上传旁路），与 Hipot 同源模式。
// ============================================================================

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;
// 项目级 using 引入 System.Drawing，显式限定 WPF Media 类型避免 Brush 二义性
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using WpfApplication = System.Windows.Application;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>
    /// 伺服压机工位主页 ViewModel。由模块描述符经组合根解析共享依赖构造，
    /// 宿主 HomeView 的 ContentControl 按本类型经隐式模板渲染 <c>ServoPressStationView</c>。
    /// 工位运行时为强类型 <see cref="ServoPressContext"/>（描述符创建时保证）。
    /// </summary>
    public sealed class ServoPressStationViewModel : ViewModelBase, IDisposable
    {
        /// <summary>快照/曲线刷新间隔（ms）：RTU 快档默认 100ms，界面 200ms 足够且不抢占串口</summary>
        private const int RefreshIntervalMs = 200;

        private readonly ServoPressContext _context;
        private readonly IProfileManager _profileManager;
        private readonly IConfigManager _configManager;
        private readonly ITestResultPersistenceService _persistenceService;
        private readonly IScanManager _scanManager;
        private readonly INotificationService _notification;
        private readonly SysSharedResources _sysSharedResources;
        private readonly ResultUploadPayloadAssembler? _uploadAssembler;
        private readonly ResultUploadDispatcher? _uploadDispatcher;
        private readonly UploadPlanProvider? _uploadPlanProvider;

        private IReadOnlyList<string> _profiles = [string.Empty];
        private string _selectedProfile = string.Empty;
        private string _manualBarcode = string.Empty;
        private string _currentStateName = string.Empty;
        private ServoPressSnapshot _snapshot = ServoPressSnapshot.Empty;
        private bool? _overallIsOk;
        private MediaBrush _overallResultBackgroundBrush = MediaBrushes.Transparent;

        /// <summary>实时快照/步序列表/曲线刷新（200ms 刻度，常开：待机也要显示 PLC 状态）</summary>
        private readonly DispatcherTimer _refreshTimer;

        /// <summary>实时数据刷新完成（视图据此把曲线原始点推给 ScottPlot 控件）</summary>
        public event EventHandler? LiveDataUpdated;

        /// <param name="context">本工位伺服压机上下文（状态机/采样器/PLC 解析）</param>
        /// <param name="profileManager">档案管理器（档案下拉数据源）</param>
        /// <param name="configManager">配置管理器（档案选择持久化到 StationSettings）</param>
        /// <param name="persistenceService">测试结果持久化服务（DB 总保存 + 开关控制的文件落盘）</param>
        /// <param name="scanManager">扫码枪管理器（手动码标记：开自动扫码时不得再触发扫码枪）</param>
        /// <param name="notification">界面通知服务（保存失败/状态机异常告警卡片）</param>
        /// <param name="sysSharedResources">共享资源（当前登录用户名）</param>
        /// <param name="uploadAssembler">上传组装器（可选旁路，未注册容器时为 null）</param>
        /// <param name="uploadDispatcher">上传调度器（可选旁路，未注册容器时为 null）</param>
        /// <param name="uploadPlanProvider">模块上传编排解析器（未注册容器时为 null = 全量上传）</param>
        public ServoPressStationViewModel(
            ServoPressContext context,
            IProfileManager profileManager,
            IConfigManager configManager,
            ITestResultPersistenceService persistenceService,
            IScanManager scanManager,
            INotificationService notification,
            SysSharedResources sysSharedResources,
            ResultUploadPayloadAssembler? uploadAssembler = null,
            ResultUploadDispatcher? uploadDispatcher = null,
            UploadPlanProvider? uploadPlanProvider = null)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _persistenceService = persistenceService ?? throw new ArgumentNullException(nameof(persistenceService));
            _scanManager = scanManager ?? throw new ArgumentNullException(nameof(scanManager));
            _notification = notification ?? throw new ArgumentNullException(nameof(notification));
            _sysSharedResources = sysSharedResources ?? throw new ArgumentNullException(nameof(sysSharedResources));
            _uploadAssembler = uploadAssembler;
            _uploadDispatcher = uploadDispatcher;
            _uploadPlanProvider = uploadPlanProvider;

            StationName = context.StationName;
            StationNumber = context.StationNumber;
            _currentStateName = context.StateMachine.CurrentState;

            // 档案下拉：首项为空 = 无档案（无默认档案概念，未选择即无档案）
            List<string> profiles = [string.Empty, .. profileManager.GetProfileNamesByModule(context.ModuleId)];
            _profiles = profiles;
            _selectedProfile = profiles.Contains(context.ProfileName) ? context.ProfileName : string.Empty;

            BuildFigures();
            RebuildStepRows();
            RebuildDataChainPlaceholder();

            context.StateMachine.StateChanged += OnStateChanged;
            context.StateMachine.Faulted += OnStateMachineFaulted;
            _context.SerialNumberChanged += OnSerialNumberChanged;
            _context.ErrorReported += OnContextErrorReported;
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
            _profileManager.ProfilesChanged += OnProfilesChanged;

            ConfirmBarcodeCommand = ReactiveCommand.Create(ConfirmBarcode);
            ClearBarcodeCommand = ReactiveCommand.Create(ClearBarcode);
            ResetAlarmCommand = ReactiveCommand.CreateFromTask(ResetAlarmAsync);
            HomeReturnCommand = ReactiveCommand.CreateFromTask(HomeReturnAsync);

            ServoPressUnitContext.Changed += OnUnitContextChanged;

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RefreshIntervalMs) };
            _refreshTimer.Tick += OnRefreshTimerTick;
            _refreshTimer.Start();

            RefreshSnapshot();
        }

        #region 工位与状态信息

        /// <summary>工位名称（全局唯一）</summary>
        public string StationName { get; }

        /// <summary>工位号（从 1 开始）</summary>
        public int StationNumber { get; }

        /// <summary>状态机当前状态名（内部常量，英文）</summary>
        public string CurrentStateName => _currentStateName;

        /// <summary>本地化状态文本（模块负责本地化，主页仅消费显示名）</summary>
        public string StateText => _context.CurrentStateDisplayName;

        /// <summary>测试进行中（阶段判定由模块映射，主页不认识具体状态常量）</summary>
        public bool IsTesting => _context.IsTesting;

        #endregion

        #region 档案与条码

        /// <summary>可选测试档案名称列表（首项为空 = 无档案；档案变更时重建）</summary>
        public IReadOnlyList<string> Profiles => _profiles;

        /// <summary>当前选中档案名（空 = 无档案；切换即写回上下文并持久化选择）</summary>
        public string SelectedProfile
        {
            get => _selectedProfile;
            set
            {
                // ComboBox 清空选中时会回写 null，归一为无档案（字段恒非 null）
                string profileName = value ?? string.Empty;
                string old = _selectedProfile;
                this.RaiseAndSetIfChanged(ref _selectedProfile, profileName);
                if (profileName == old)
                {
                    return;
                }

                // 切换档案（可为空 = 无档案）：写回上下文，完成状态与后续测试按新档案执行
                _context.ProfileName = profileName;
                _context.Profile = profileName.Length == 0
                    ? null
                    : _profileManager.GetProfile(profileName);

                // 档案换了步序：主页步序列表与数据链占位立即按新档案重建
                RebuildStepRows();
                RebuildDataChainPlaceholder();

                // 记录本次选择（下次启动自动选中；选择无档案同样记录）
                PersistProfileSelection(profileName);
            }
        }

        /// <summary>手动输入的二维码/条码</summary>
        public string ManualBarcode
        {
            get => _manualBarcode;
            set => this.RaiseAndSetIfChanged(ref _manualBarcode, value);
        }

        /// <summary>确认条码命令（写入挂起条码并自动进入序列号校验）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ConfirmBarcodeCommand { get; }

        /// <summary>清空条码输入命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> ClearBarcodeCommand { get; }

        private void ConfirmBarcode()
        {
            string barcode = ManualBarcode?.Trim() ?? string.Empty;
            if (barcode.Length == 0)
            {
                if (_context.StationSection.RequireSerialNumberBeforeStart)
                {
                    RaiseOperationFailure("请先扫描/输入序列号（软件触发模式要求先校验序列号再测试）");
                    return;
                }

                // 未要求序列号时：时间戳兜底（与共享主页完成状态同格式）；输入框保持为空
                barcode = DateTime.Now.ToString("yyyyMMddHHmmssfff");
            }

            // 先标记手动码：开自动扫码时不得再触发扫码枪，也不得用扫码结果覆盖本码
            _scanManager.NotifyManualSerialSubmitted(StationName);
            _ = _context.SubmitSerialNumberAsync(barcode);
        }

        private void ClearBarcode()
        {
            ManualBarcode = string.Empty;
            _ = _context.ClearSerialNumberAndResetAsync();
        }

        /// <summary>
        /// 通过配置系统记录工位上一次选择的档案（写入 StationSettings.Stations 工位段，
        /// 应用程序启动时自动选中）
        /// </summary>
        private void PersistProfileSelection(string profileName)
        {
            try
            {
                _configManager.Update<StationSettings>(station =>
                {
                    // 按工位名定位配置项（缺失时补建），不依赖列表顺序
                    StationHardwareConfig? stationConfig = FindStationConfig(station.Stations, StationName);
                    if (stationConfig is null)
                    {
                        stationConfig = new StationHardwareConfig { StationName = StationName };
                        station.Stations.Add(stationConfig);
                    }

                    stationConfig.ProfileName = profileName;
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error(
                    $"工位 {StationName} 档案选择持久化失败：{ex.Message}", ex, "ServoPress", category: LogCategory.Config);
            }
        }

        /// <summary>
        /// 按工位名查找硬件配置项（忽略大小写；工位列表来自并发字典枚举，
        /// 顺序与配置列表不保证一致，不能按索引对位）
        /// </summary>
        private static StationHardwareConfig? FindStationConfig(
            IReadOnlyList<StationHardwareConfig> stations, string stationName)
            => stations.FirstOrDefault(s =>
                string.Equals(s.StationName, stationName, StringComparison.OrdinalIgnoreCase));

        #endregion

        #region 测试信息与总结果

        private string _currentSerialText = "-";

        /// <summary>本轮序列号（校验通过后显示；无序列号为 "-"）</summary>
        public string CurrentSerialText
        {
            get => _currentSerialText;
            private set => this.RaiseAndSetIfChanged(ref _currentSerialText, value);
        }

        /// <summary>总结果（本轮整体 OK/NG；未测试为 null → 文本显示 "-"）</summary>
        public bool? OverallIsOk
        {
            get => _overallIsOk;
            private set
            {
                this.RaiseAndSetIfChanged(ref _overallIsOk, value);
                this.RaisePropertyChanged(nameof(OverallResultText));
            }
        }

        /// <summary>总结果文本（未测试 "N/A"；恒显常量 OK/NG，与语言设置无关）</summary>
        public string OverallResultText => OverallIsOk switch
        {
            null => "N/A",
            true => "OK",
            false => "NG",
        };

        /// <summary>总结果色块背景（OK=SuccessBrush，NG=DangerBrush，未测试=透明）</summary>
        public MediaBrush OverallResultBackgroundBrush
        {
            get => _overallResultBackgroundBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallResultBackgroundBrush, value);
        }

        /// <summary>从应用主题资源取画刷（资源缺失回退透明；主题切换随资源实例联动）</summary>
        private static MediaBrush ThemeBrush(string resourceKey)
            => WpfApplication.Current?.TryFindResource(resourceKey) is MediaBrush themeBrush
                ? themeBrush
                : MediaBrushes.Transparent;

        private void UpdateOverallResultVisual()
            => OverallResultBackgroundBrush = OverallIsOk switch
            {
                true => ThemeBrush("SuccessBrush"),
                false => ThemeBrush("DangerBrush"),
                _ => MediaBrushes.Transparent,
            };

        #endregion

        #region 步序列表（实时）

        /// <summary>步序行集合（按档案步序建立，实时刷新实测列）</summary>
        public ObservableCollection<ServoPressLiveStepRowViewModel> Steps { get; } = [];

        /// <summary>本轮数据链结果（按 ItemResults 顺序展示，过滤隐藏项；新测试开始时清空）</summary>
        public ObservableCollection<ServoPressDataChainResultRowViewModel> DataChainResults { get; } = [];

        /// <summary>当前步序号（无步序/未运行时 0）</summary>
        public int CurrentStepNumber => _snapshot.CurrentStep;

        /// <summary>按当前档案重建步序列表（无档案时为空列表）</summary>
        private void RebuildStepRows()
        {
            Steps.Clear();
            ServoPressProfileSection? profile = _context.RunSettings;
            if (profile is null)
            {
                return;
            }

            ServoPressUnitConverter converter = _context.StationSection.UnitConverter;
            foreach (ServoPressStep step in profile.ActiveSteps)
            {
                Steps.Add(new ServoPressLiveStepRowViewModel(step, converter));
            }
        }

        /// <summary>
        /// 按当前档案的数据链输出节点重建占位行（测试开始/切换档案/结果未产生前）：
        /// 与共享主页同一筛选口径（启用的可见 Output 节点，按排序号升序），
        /// 提前告知操作者将要测试的项；完成后由实际结果替换。
        /// </summary>
        private void RebuildDataChainPlaceholder()
        {
            DataChainResults.Clear();
            ProcessingGraphDefinition? graph = _context.Profile?.DataGraph;
            if (graph is null)
            {
                return;
            }

            foreach (GraphNode node in graph.Nodes
                .Where(n => n is not null && n.Kind == NodeKind.Output && n.Enabled && !n.IsHidden)
                .OrderBy(n => n.SortNumber))
            {
                DataChainResults.Add(new ServoPressDataChainResultRowViewModel(node));
            }
        }

        /// <summary>按采样切片刷新步序列表实测列（每 200ms 一次）</summary>
        private void RefreshStepRows()
        {
            IReadOnlyList<ServoPressStepSample> samples = _context.Sampler.StepSamples;
            if (Steps.Count == 0 && samples.Count > 0)
            {
                // 无档案但已观测到步序（现场用 PLC 内部任务跑）：按已观测步补列表
                ServoPressUnitConverter converter = _context.StationSection.UnitConverter;
                foreach (ServoPressStepSample sample in samples)
                {
                    Steps.Add(new ServoPressLiveStepRowViewModel(
                        new ServoPressStep { StepSortNumber = sample.StepNumber }, converter));
                }
            }

            foreach (ServoPressLiveStepRowViewModel row in Steps)
            {
                ServoPressStepSample? sample = samples.FirstOrDefault(s => s.StepNumber == row.StepNumber);
                row.Update(sample, _snapshot.CurrentStep);
            }
        }

        #endregion

        #region 关键结果项（PLC 实时快照，不读数据链）

        /// <summary>底部关键结果项（固定 14 项，每 200ms 刷新数值；7 列 × 2 行）</summary>
        public ObservableCollection<ServoPressFigureViewModel> Figures { get; } = [];

        /// <summary>
        /// 建立固定关键结果项（标签走资源键，语言切换时随刷新自动更新）。
        /// 按 5 列 × 2 行存放（精简为人工点检最关心的 10 项）：
        ///   第一行 = 伺服状态（合并使能）/ 当前步序 / 实时压力 / 当前位置 / 实时速度，
        ///   第二行 = 最大压力 / 最大压力位置 / 终点压力 / 终点压力位置 / 故障码（显示故障信息文本）。
        /// </summary>
        private void BuildFigures()
        {
            Figures.Add(new("SP_Fig_State"));
            Figures.Add(new("SP_Fig_Step"));
            Figures.Add(new("SP_Fig_RealtimePressure"));
            Figures.Add(new("SP_Fig_CurrentPosition"));
            Figures.Add(new("SP_Fig_Speed"));
            Figures.Add(new("SP_Fig_MaxPressure"));
            Figures.Add(new("SP_Fig_MaxPressurePos"));
            Figures.Add(new("SP_Fig_EndPressure"));
            Figures.Add(new("SP_Fig_EndPressurePos"));
            Figures.Add(new("SP_Fig_Fault"));
        }

        /// <summary>读取最新快照并刷新关键结果项/实时压力/错误信息/步序列表（UI 线程）</summary>
        private void RefreshSnapshot()
        {
            _snapshot = _context.LatestSnapshot;
            ServoPressStationSection station = _context.StationSection;
            ServoPressUnitConverter converter = station.UnitConverter;
            string unit = converter.UnitName;
            string pressureFormat = "F" + Math.Clamp(station.PressureDecimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);
            string positionFormat = "F" + Math.Clamp(station.PositionDecimals, SavedValueRounding.MinDecimalPlaces, SavedValueRounding.MaxDecimalPlaces);

            string currentPressureText = _snapshot.HasData
                ? converter.FormatFromKg(_snapshot.PressureKg)
                : "--";
            string currentErrorText = ResolveCurrentErrorText();

            string enableText = _snapshot.EnableState != 0 || _snapshot.SoftwareEnableState != 0
                ? LanguageManager.Instance["SP_Fig_ServoEnabled"]
                : LanguageManager.Instance["SP_Fig_ServoDisabled"];
            Figures[0].Value = _snapshot.HasData
                ? $"{((ServoDriverState)_snapshot.State).ToDisplayText()} · {enableText}"
                : "—";
            Figures[1].Value = _snapshot.CurrentStep > 0 ? _snapshot.CurrentStep.ToString() : "—";
            Figures[2].Value = $"{currentPressureText} {unit}";
            Figures[3].Value = _snapshot.HasData ? $"{_snapshot.PositionMm.ToString(positionFormat)} mm" : "—";
            Figures[4].Value = _snapshot.HasData ? _snapshot.SpeedMmPerSec.ToString("F1") + " mm/s" : "—";
            Figures[5].Value = $"{converter.FormatFromKg(_snapshot.MaxPressureKg)} {unit}";
            Figures[6].Value = $"{_snapshot.MaxPositionMm.ToString(positionFormat)} mm";
            Figures[7].Value = $"{converter.FormatFromKg(_snapshot.EndPressureKg)} {unit}";
            Figures[8].Value = $"{_snapshot.EndPositionMm.ToString(positionFormat)} mm";
            Figures[9].Value = _snapshot.NgCode == 0
                ? "—"
                : ServoPressEnumText.ToFaultDisplayText(_snapshot.NgCode);

            // 保留单独属性供旧绑定/页面复用；主页展示统一走 Figures
            CurrentPressureText = currentPressureText;
            CurrentPressureUnit = unit;
            CurrentErrorText = currentErrorText;
            TriggerModeText = station.TriggerMode switch
            {
                ServoPressTriggerMode.Software => station.TriggerLogic == ServoPressSoftwareTriggerLogic.DualIo
                    ? "软件触发 · 双IO（启动+第二触发点）"
                    : string.Empty,
                ServoPressTriggerMode.Hybrid => "混合触发（不支持序列号先校验）",
                _ => "IO 触发（不支持序列号先校验）"
            };
            TriggerStatusText = _context.TriggerStatusText;

            this.RaisePropertyChanged(nameof(CurrentStepNumber));
            this.RaisePropertyChanged(nameof(IsTesting));
            this.RaisePropertyChanged(nameof(HomeActionsEnabled));

            RefreshStepRows();
            LiveDataUpdated?.Invoke(this, EventArgs.Empty);
        }

        private string ResolveCurrentErrorText()
        {
            if (!string.IsNullOrWhiteSpace(_context.ErrorMessage))
            {
                return _context.ErrorMessage!;
            }
            if (_context.LastEvaluation is { } evaluation
                && (evaluation.PressResult != ServoPressPressResult.Ok || evaluation.NgCode != 0))
            {
                return evaluation.NgCode != 0
                    ? $"压机NG代码 {evaluation.NgCode}：{ServoPressEnumText.ToFaultDisplayText(evaluation.NgCode)}"
                    : evaluation.PressReason;
            }
            if (_snapshot.HasData)
            {
                if (_snapshot.NgCode != 0)
                {
                    return $"压机NG代码 {_snapshot.NgCode}：{ServoPressEnumText.ToFaultDisplayText(_snapshot.NgCode)}";
                }
                if (_snapshot.IsFaultState)
                {
                    return $"压机异常：{((ServoDriverState)_snapshot.State).ToDisplayText()}";
                }
                if (_snapshot.IsProductNg)
                {
                    return "压机产品 NG，请先点击“报警清除/复位回原”";
                }
            }
            return "无报警/正常";
        }

        /// <summary>实时曲线快照（单条压力-位移；无点返回空集合）</summary>
        public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves() => _context.GetLiveCurves();

        #endregion

        private string _currentPressureText = "--";
        private string _currentPressureUnit = "N";
        private string _currentErrorText = "无报警/正常";
        private string _triggerModeText = string.Empty;
        private string _triggerStatusText = string.Empty;

        /// <summary>主页报警清除/复位回原是否可点：仅按运行状态保护（非权限门控）；Download/Running 禁用，Completed/NG 可复位。</summary>
        public bool HomeActionsEnabled => !_context.IsTesting;

        /// <summary>主页大号实时压力（当前显示单位；无数据 "--"）</summary>
        public string CurrentPressureText
        {
            get => _currentPressureText;
            private set => this.RaiseAndSetIfChanged(ref _currentPressureText, value);
        }

        /// <summary>实时压力显示单位名</summary>
        public string CurrentPressureUnit
        {
            get => _currentPressureUnit;
            private set => this.RaiseAndSetIfChanged(ref _currentPressureUnit, value);
        }

        /// <summary>当前错误信息（NG/故障/通讯/许可/触发等；正常为“无报警/正常”）</summary>
        public string CurrentErrorText
        {
            get => _currentErrorText;
            private set => this.RaiseAndSetIfChanged(ref _currentErrorText, value);
        }

        /// <summary>触发模式说明</summary>
        public string TriggerModeText
        {
            get => _triggerModeText;
            private set
            {
                this.RaiseAndSetIfChanged(ref _triggerModeText, value);
                this.RaisePropertyChanged(nameof(HasTriggerInfo));
            }
        }

        /// <summary>当前触发联锁/武装状态提示</summary>
        public string TriggerStatusText
        {
            get => _triggerStatusText;
            private set
            {
                this.RaiseAndSetIfChanged(ref _triggerStatusText, value);
                this.RaisePropertyChanged(nameof(HasTriggerInfo));
            }
        }

        /// <summary>是否存在触发说明/状态文字（均为空时整行折叠，避免卡片顶部留白）</summary>
        public bool HasTriggerInfo =>
            !string.IsNullOrWhiteSpace(TriggerModeText) || !string.IsNullOrWhiteSpace(TriggerStatusText);

        #region 操作条命令（仅保留报警清除/复位回原，其余手动能力已迁至设备调试页）

        /// <summary>报警清除（F0-00 脉冲；操作员免权限；Completed 时同步复位回待机便于下一轮）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ResetAlarmCommand { get; }

        /// <summary>复位回原（F3-04 脉冲；操作员免权限；Completed 时同步复位回待机）</summary>
        public ReactiveCommand<RxVoid, RxVoid> HomeReturnCommand { get; }

        /// <summary>报警清除/复位回原期间防重入</summary>
        private bool _homeActionBusy;

        private async Task ResetAlarmAsync()
        {
            if (_homeActionBusy) return;
            _homeActionBusy = true;
            try
            {
                await SafeWriteAsync(async () =>
                {
                    bool ok = await _context.ClearAlarmFromHomeAsync().ConfigureAwait(false);
                    if (ok)
                    {
                        RaiseOperationSuccess("报警清除已发送");
                    }
                    // 失败不再另发卡：context 写 ErrorMessage 已由 OnContextErrorReported 落右下角卡片
                    RefreshSnapshot();
                });
            }
            finally
            {
                _homeActionBusy = false;
            }
        }

        private async Task HomeReturnAsync()
        {
            if (_homeActionBusy) return;
            _homeActionBusy = true;
            try
            {
                await SafeWriteAsync(async () =>
                {
                    bool ok = await _context.HomeReturnFromHomeAsync().ConfigureAwait(false);
                    if (ok)
                    {
                        RaiseOperationSuccess("复位回原已发送");
                    }
                    // 失败不再另发卡：context 写 ErrorMessage 已由 OnContextErrorReported 落右下角卡片
                    RefreshSnapshot();
                });
            }
            finally
            {
                _homeActionBusy = false;
            }
        }

        private void RaiseOperationSuccess(string message)
            => ExecuteOnUIThread(() => _notification.RaiseCard(
                key: $"SP_OP|{StationName}",
                level: AppMessageLevel.Info,
                title: StationName,
                message: message,
                ack: true,
                sticky: false));

        /// <summary>执行一次写操作并隔离异常（手动操作失败只提示，不影响状态机）</summary>
        private async Task SafeWriteAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (PlcNotConnectedException)
            {
                RaiseOperationFailure(LanguageManager.Instance["SP_Err_PlcNotConnected"]);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[{StationName}] 手动操作失败：{ex.Message}", ex, "ServoPress", category: LogCategory.Test);
                RaiseOperationFailure(ex.Message);
            }
        }

        private void RaiseOperationFailure(string message)
            => ExecuteOnUIThread(() => _notification.RaiseCard(
                key: $"SP_OP|{StationName}",
                level: AppMessageLevel.Warning,
                title: StationName,
                message: message,
                ack: true,
                sticky: false));

        #endregion

        #region 状态机联动

        private void OnStateChanged(object? sender, string state)
        {
            ExecuteOnUIThread(() =>
            {
                _currentStateName = state;
                this.RaisePropertyChanged(nameof(StateText));
                this.RaisePropertyChanged(nameof(CurrentStateName));
                this.RaisePropertyChanged(nameof(IsTesting));
                this.RaisePropertyChanged(nameof(HomeActionsEnabled));

                // 按模块映射的通用阶段联动（主页不认识具体状态常量）
                switch (_context.GetPhase(state))
                {
                    case RuntimePhase.BarcodeCheck:
                        RefreshSerialInfo();
                        break;

                    case RuntimePhase.RunForward:
                        // 新一轮测试开始：总结果复位、重建数据链占位与步序列表
                        OverallIsOk = null;
                        UpdateOverallResultVisual();
                        RebuildDataChainPlaceholder();
                        RebuildStepRows();
                        break;

                    case RuntimePhase.Completed:
                        // 结果就绪：刷新总结果并触发持久化保存链路
                        ApplyResult();
                        _ = CaptureAndSaveAsync();
                        break;
                }
            });
        }

        /// <summary>
        /// 状态机事件处理异常进入 Error 时的 UI 告警（粘滞卡片，仅人工确认/关闭）。
        /// 日志留痕已由 StateMachine.RaiseFault 完成，本处只负责面向操作员的告警。
        /// </summary>
        private void OnStateMachineFaulted(object? sender, StateMachineFaultedEventArgs e)
        {
            string stateText = string.IsNullOrEmpty(e.State) ? "启动初始状态" : e.State;
            ExecuteOnUIThread(() =>
            {
                _notification.RaiseCard(
                    key: $"FSM_FAULT|{StationName}|{e.UtcTimestamp:yyyyMMddHHmmss}",
                    level: AppMessageLevel.Error,
                    title: StationName,
                    message: $"状态机在 '{stateText}' 处理异常，已进入错误状态：{e.Exception.Message}",
                    ack: true,
                    sticky: true);
            });
        }

        /// <summary>序列号变更回调（状态机后台轮询线程触发）：切回 UI 线程刷新信息区</summary>
        private void OnSerialNumberChanged(object? sender, EventArgs e)
            => ExecuteOnUIThread(RefreshSerialInfo);

        /// <summary>
        /// 工位错误上报（状态机写 ErrorMessage：急停/超时/PLC 失联/校验失败等）→ 右下角粘滞卡片。
        /// 与容阻/绝缘/内阻模块同口径（context 声明 UsesInAppErrorNotification，组合根不再弹居中阻塞窗）。
        /// </summary>
        private void OnContextErrorReported(object? sender, StationErrorEventArgs e)
            => ExecuteOnUIThread(() => _notification.RaiseCard(
                key: $"RT_ERROR|{_context.ModuleId}|{StationName}|{e.Message}",
                level: AppMessageLevel.Error,
                title: StationName,
                message: e.Message,
                ack: true,
                sticky: true));

        private void RefreshSerialInfo()
        {
            string serial = _context.StationCode;
            CurrentSerialText = string.IsNullOrEmpty(serial) ? "-" : serial;
        }

        /// <summary>按本轮合成结果刷新总结果（Completed 阶段触发）</summary>
        private void ApplyResult()
        {
            GraphExecutionResult? result = _context.CurrentResult;
            if (result is null)
            {
                return;
            }

            OverallIsOk = result.OverallOk;
            UpdateOverallResultVisual();
            DataChainResults.Clear();
            foreach (TestItemResult item in result.ItemResults.Where(item => !item.IsHidden).OrderBy(item => item.SortNumber))
            {
                DataChainResults.Add(new ServoPressDataChainResultRowViewModel(item));
            }
        }

        #endregion

        #region 定时刷新

        private void OnRefreshTimerTick(object? sender, EventArgs e) => RefreshSnapshot();

        private void OnUnitContextChanged(object? sender, EventArgs e)
            => ExecuteOnUIThread(() =>
            {
                foreach (ServoPressLiveStepRowViewModel row in Steps)
                {
                    row.RefreshDisplay();
                }
            });

        #endregion

        #region 保存链路（照抄共享主页同源模式，模块内自持）

        /// <summary>
        /// 保存本次测试结果（DB 总保存 + 开关控制的文件落盘 + 落库成功后上传旁路）。
        /// 无图表截图（曲线原始点经 PersistenceRequests 入库，可重建）；全链路异常隔离，不打断测试流程。
        /// </summary>
        private async Task CaptureAndSaveAsync()
        {
            try
            {
                GraphExecutionResult? result = _context.CurrentResult;

                TestResultPersistenceContext persistenceContext = new()
                {
                    StationNumber = StationNumber,
                    StationName = StationName,
                    SerialNumber = _context.StationCode,
                    ArchiveName = _context.ProfileName,
                    StartedAt = _context.TestStartedAt,
                    FinishedAt = _context.TestFinishedAt,
                    ExecutionResult = result,
                    ChartPng = null,
                    PanelPng = null,
                    ModuleId = _context.ModuleId,
                    OperatorName = _sysSharedResources.NowLoginUser?.UserName ?? string.Empty,
                    // 档案「浮点数精度」开关：开启时保存/上传链路按此位数 Math.Round（关闭 = 原始精度）
                    SavedValueDecimalPlaces = _context.Profile?.EffectiveSavedValueDecimalPlaces,
                };

                // 离开 UI 线程执行落库/落盘（服务内部全程异常隔离）；返回值仅用于上报，不抛
                PersistenceSaveResult saveResult = await Task.Run(() => _persistenceService.SaveAsync(persistenceContext));

                // 落盘失败 → 右下角粘滞卡片（非阻塞、不自动关闭），仅由确认/关闭叉移除
                if (saveResult.FileFailure is { } kind)
                {
                    string message = LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                        + (saveResult.FileMessage ?? FileSaveExceptionClassifier.LocalizedMessage(kind));
                    _notification.RaiseCard(
                        key: $"SAVE|{StationName}|{saveResult.SerialNumber}",
                        level: AppMessageLevel.Error,
                        title: StationName,
                        message: message,
                        ack: true,
                        sticky: true);
                }

                // 入库失败 → 工位级告警（数据已进 Spool，等待自动补传）
                if (!saveResult.DatabaseSaved)
                {
                    _notification.RaiseCard(
                        key: $"DB_SAVE|{StationName}|{saveResult.SerialNumber}",
                        level: AppMessageLevel.Error,
                        title: StationName,
                        message: $"入库失败，数据已写入 Spool 等待自动补传 (SN={saveResult.SerialNumber ?? "无"})",
                        ack: true,
                        sticky: true);
                }

                // 落库成功后触发结果上传（保证上传内容一定已持久化）。
                // 先请模块产出上传编排（无贡献/异常 → null，装配器按全量装配）。
                // fire-and-forget：调度器内部已逐通道异常隔离，绝不阻塞/影响测试与落库主链路。
                if (saveResult.DatabaseSaved && _uploadAssembler is not null && _uploadDispatcher is not null)
                {
                    UploadPlan? uploadPlan = result is null ? null : _uploadPlanProvider?.Build(persistenceContext, result);
                    TestResultUploadPayload? uploadPayload = _uploadAssembler.Assemble(persistenceContext, uploadPlan);
                    if (uploadPayload is not null)
                    {
                        ResultUploadDispatcher dispatcher = _uploadDispatcher;
                        _ = Task.Run(() => dispatcher.DispatchAsync(uploadPayload));
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error(
                    $"工位 {StationName} 测试数据保存失败：{ex.Message}", ex, "ServoPress", category: LogCategory.Data);

                // 兜底：保存流程整体异常也按落盘失败归类上报粘滞卡片
                FileSaveFailureKind fallbackKind = FileSaveExceptionClassifier.Classify(ex);
                _notification.RaiseCard(
                    key: $"SAVE|{StationName}|{_context.StationCode}",
                    level: AppMessageLevel.Error,
                    title: StationName,
                    message: LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                        + FileSaveExceptionClassifier.LocalizedMessage(fallbackKind),
                    ack: true,
                    sticky: true);
            }
        }

        #endregion

        #region 语言与档案联动

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "item[]")
            {
                ExecuteOnUIThread(() =>
                {
                    this.RaisePropertyChanged(nameof(StateText));
                    foreach (ServoPressLiveStepRowViewModel row in Steps)
                    {
                        row.RefreshDisplay();
                    }
                    RefreshSnapshot();
                });
            }
        }

        private void OnProfilesChanged(object? sender, EventArgs e) => ExecuteOnUIThread(RefreshProfiles);

        /// <summary>
        /// 重建档案下拉列表；当前选中档案已不存在时归一为无档案
        /// （走既有 setter：清上下文档案并持久化归无档案）；
        /// 档案仍存在时重载上下文档案实例（档案内容保存后即时生效）。
        /// </summary>
        private void RefreshProfiles()
        {
            List<string> profiles =
            [
                string.Empty,
                .. _profileManager.GetProfileNamesByModule(_context.ModuleId).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            ];

            if (_selectedProfile.Length > 0 && !profiles.Contains(_selectedProfile))
            {
                // 先归一选中项（setter 内写回上下文与持久化），再刷新列表
                SelectedProfile = string.Empty;
            }
            else if (_selectedProfile.Length > 0)
            {
                // 档案内容保存后内存缓存实例已整体替换，重载上下文引用（步序列表随之重建）
                _context.Profile = _profileManager.GetProfile(_selectedProfile);
                RebuildStepRows();
                RebuildDataChainPlaceholder();
            }

            _profiles = profiles;
            this.RaisePropertyChanged(nameof(Profiles));
        }

        #endregion

        /// <summary>
        /// 退订外部事件并停止计时器，由宿主在重建工位列表前调用，防止事件泄漏。
        /// </summary>
        public void Dispose()
        {
            _refreshTimer.Stop();
            _refreshTimer.Tick -= OnRefreshTimerTick;
            ServoPressUnitContext.Changed -= OnUnitContextChanged;
            _context.StateMachine.StateChanged -= OnStateChanged;
            _context.StateMachine.Faulted -= OnStateMachineFaulted;
            _context.SerialNumberChanged -= OnSerialNumberChanged;
            _context.ErrorReported -= OnContextErrorReported;
            LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
            _profileManager.ProfilesChanged -= OnProfilesChanged;
        }
    }

    /// <summary>数据链结果行：名称 / 数值 / 判定（数据来自本轮 GraphExecutionResult.ItemResults）</summary>
    public sealed class ServoPressDataChainResultRowViewModel
    {
        /// <summary>按数据链输出节点建立占位行（未测试：数值/判定均显示 "-" / "N/A"）。</summary>
        public ServoPressDataChainResultRowViewModel(GraphNode node)
        {
            ItemName = string.IsNullOrWhiteSpace(node.Name) ? "-" : node.Name;
            ValueText = "-";
            IsOk = true;
            IsJudged = false;
            IsPlaceholder = true;
        }

        public ServoPressDataChainResultRowViewModel(TestItemResult item)
        {
            ItemName = string.IsNullOrWhiteSpace(item.ItemName) ? "-" : item.ItemName;
            ValueText = FormatValue(item);
            IsOk = !item.IsJudged || (item.IsSuccess && item.IsOk);
            IsJudged = item.IsJudged;
        }

        public string ItemName { get; }

        public string ValueText { get; }

        public bool IsOk { get; }

        public bool IsJudged { get; }

        /// <summary>占位行（尚未产生本轮结果）</summary>
        public bool IsPlaceholder { get; }

        public string ResultText => IsOk ? (IsJudged ? "OK" : "N/A") : "NG";

        private static string FormatValue(TestItemResult item)
        {
            if (!string.IsNullOrEmpty(item.StringValue))
            {
                return item.StringValue;
            }

            if (item.OutputAxis != OutputAxis.None)
            {
                List<string> parts = [];
                if (item.OutputAxis is OutputAxis.X or OutputAxis.XAndY && item.XValue.HasValue)
                {
                    parts.Add($"{item.XLabel ?? "X"}: {item.XValue.Value.ToString("F3", CultureInfo.InvariantCulture)}");
                }

                if (item.OutputAxis is OutputAxis.Y or OutputAxis.XAndY && item.YValue.HasValue)
                {
                    parts.Add($"{item.YLabel ?? "Y"}: {item.YValue.Value.ToString("F3", CultureInfo.InvariantCulture)}");
                }

                if (parts.Count > 0)
                {
                    return string.Join(" / ", parts);
                }
            }

            if (item.Value.HasValue)
            {
                string valueText = item.Value.Value.ToString("F3", CultureInfo.InvariantCulture);
                return string.IsNullOrWhiteSpace(item.Unit) ? valueText : $"{valueText} {item.Unit}";
            }

            return "-";
        }
    }

    /// <summary>底部关键结果项：资源键标签 + 实时数值（数值每 200ms 由主页写入）</summary>
    public sealed class ServoPressFigureViewModel : ViewModelBase
    {
        private string _value = "—";

        /// <param name="labelKey">标签资源键（语言切换后随下次刷新自动更新）</param>
        public ServoPressFigureViewModel(string labelKey) => LabelKey = labelKey;

        /// <summary>标签资源键</summary>
        public string LabelKey { get; }

        /// <summary>本地化标签</summary>
        public string Label => LanguageManager.Instance[LabelKey];

        /// <summary>实时数值文本</summary>
        public string Value
        {
            get => _value;
            set
            {
                this.RaiseAndSetIfChanged(ref _value, value);
                this.RaisePropertyChanged(nameof(Label));
            }
        }
    }
}
