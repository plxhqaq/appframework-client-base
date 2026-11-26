// ============================================================================
//  文件：HipotTestStationViewModel.cs
//  说明：绝缘耐压测试模块自定义工位主页 ViewModel（宿主首个自定义主页实例）。
//        布局：上方通用操作区（工位名/状态徽标/档案下拉/条码手动输入/总结果色块）
//              + 下方两张测试结果信息卡片（直流耐压 / 绝缘电阻）。
//        行为（照抄共享 StationViewModel 同源模式，模块内自持）：
//        - 状态机 StateChanged 按 GetPhase 阶段分流：BarcodeCheck 刷新序列号、
//          RunForward 卡片置"测试中"并启动已用时间计时、Completed 刷新卡片+总结果
//          并触发持久化保存链路、Idle 中断回退恢复卡片；
//        - 保存链路自持：TestResultPersistenceContext → ITestResultPersistenceService
//          → （落库成功后）上传组装/调度派发；持久化与上传链路零改动；
//        - 档案下拉/条码/语言切换订阅与共享页同语义（无 PLC 联动面）。
// ============================================================================

using System.ComponentModel;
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
using AppFramework.Module.HipotTest.Models;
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

namespace AppFramework.Module.HipotTest.UI.ViewModels
{
    /// <summary>
    /// 绝缘耐压测试工位主页 ViewModel。由模块描述符经组合根解析共享依赖构造，
    /// 宿主 HomeView 的 ContentControl 按本类型经隐式模板渲染 <c>HipotTestStationView</c>。
    /// 工位运行时为强类型 <see cref="HipotTestContext"/>（描述符创建时保证）。
    /// </summary>
    public sealed class HipotTestStationViewModel : ViewModelBase, IDisposable
    {
        private readonly HipotTestContext _context;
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

        /// <summary>测试已用时间显示刷新计时器（1s 刻度；仅测试中运行）</summary>
        private readonly DispatcherTimer _elapsedTimer;

        /// <param name="context">本工位绝缘耐压测试上下文（状态机/结果/仪表解析）</param>
        /// <param name="profileManager">档案管理器（档案下拉数据源）</param>
        /// <param name="configManager">配置管理器（档案选择持久化到 StationSettings）</param>
        /// <param name="persistenceService">测试结果持久化服务（DB 总保存 + 开关控制的文件落盘）</param>
        /// <param name="scanManager">扫码枪管理器（手动码标记：开自动扫码时不得再触发扫码枪）</param>
        /// <param name="notification">界面通知服务（保存失败/状态机异常告警卡片）</param>
        /// <param name="sysSharedResources">共享资源（当前登录用户名）</param>
        /// <param name="uploadAssembler">上传组装器（可选旁路，未注册容器时为 null）</param>
        /// <param name="uploadDispatcher">上传调度器（可选旁路，未注册容器时为 null）</param>
        /// <param name="uploadPlanProvider">模块上传编排解析器（需求2；未注册容器时为 null = 全量上传）</param>
        public HipotTestStationViewModel(
            HipotTestContext context,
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

            // 结果卡片：直流耐压（泄漏电流 mA 判定）与绝缘电阻（绝缘电阻 GΩ 判定）；
            // 数据项名与单位换算口径来自结果合成器常量（与持久化/上传同源），
            // 电压与主值同在卡片对应测试项内（电压读 XValue 通道）；
            // 实时换算入口同样取自合成器——测试中显示值与终态/持久化口径一致
            DcCard = new HipotCardViewModel(
                "HIP_CardDcTitle",
                "HIP_CardLeakageCurrent",
                HipotTestResultComposer.DcItemName,
                "mA",
                HipotTestResultComposer.ToMilliamps);
            IrCard = new HipotCardViewModel(
                "HIP_CardIrTitle",
                "HIP_CardResistance",
                HipotTestResultComposer.IrItemName,
                "GΩ",
                HipotTestResultComposer.ToGigaOhms);
            Cards = [DcCard, IrCard];
            DcCard.ResetToIdle();
            IrCard.ResetToIdle();

            // 档案下拉：首项为空 = 无档案（无默认档案概念，未选择即无档案）
            List<string> profiles = [string.Empty, .. profileManager.GetProfileNamesByModule(context.ModuleId)];
            _profiles = profiles;

            // 上次选择的档案已被删除时归一为无档案
            _selectedProfile = profiles.Contains(context.ProfileName) ? context.ProfileName : string.Empty;

            // 状态机线程 → UI 线程（事件回调在状态机线程执行）
            context.StateMachine.StateChanged += OnStateChanged;
            context.StateMachine.Faulted += OnStateMachineFaulted;

            // 序列号在状态后台轮询中消费后才写入，靠此事件反映到信息卡片
            _context.SerialNumberChanged += OnSerialNumberChanged;

            // 测试中实时数值刷新：等待循环合并状态帧/终帧后即刷（仅测试中覆盖卡片数值）
            _context.StepResultsUpdated += OnStepResultsUpdated;

            // 语言切换时刷新状态/卡片文本
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;

            // 档案增删改名后联动刷新下拉列表
            _profileManager.ProfilesChanged += OnProfilesChanged;

            ConfirmBarcodeCommand = ReactiveCommand.Create(ConfirmBarcode);
            ClearBarcodeCommand = ReactiveCommand.Create(ClearBarcode);

            // 已用时间计时器（仅 Testing 期间运行；UI 线程创建）
            _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _elapsedTimer.Tick += OnElapsedTimerTick;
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
                // 空序列号：时间戳兜底（与共享主页完成状态同格式）；输入框保持为空
                barcode = DateTime.Now.ToString("yyyyMMddHHmmssfff");
            }

            // 先标记手动码：开自动扫码时不得再触发扫码枪，也不得用扫码结果覆盖本码；
            // 空闲发起校验，校验期重复设置用新码覆盖旧码；测试中/结果驻留期属锁窗（模块内拒绝）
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
                AppLogger.Error($"工位 {StationName} 档案选择持久化失败：{ex.Message}", ex, "HipotTest", category: LogCategory.Config);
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

        #region 测试信息与结果卡片

        private string _currentSerialText = "-";

        /// <summary>本轮序列号（校验通过后显示；无序列号为 "-"）</summary>
        public string CurrentSerialText
        {
            get => _currentSerialText;
            private set => this.RaiseAndSetIfChanged(ref _currentSerialText, value);
        }

        /// <summary>测试已用时间文本（"1:42" 分:秒；未开始/未测试为 "-"）</summary>
        public string ElapsedText => _context.TestElapsed is TimeSpan elapsed
            ? $"{elapsed.Minutes}:{elapsed.Seconds:00}"
            : "-";

        /// <summary>直流耐压结果卡片（泄漏电流为判定主值）</summary>
        public HipotCardViewModel DcCard { get; }

        /// <summary>绝缘电阻结果卡片（绝缘电阻为判定主值）</summary>
        public HipotCardViewModel IrCard { get; }

        /// <summary>结果卡片集合（视图经 ItemsControl + 隐式模板渲染）</summary>
        public IReadOnlyList<HipotCardViewModel> Cards { get; }

        private bool? _overallIsOk;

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

        private MediaBrush _overallResultBackgroundBrush = MediaBrushes.Transparent;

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

        #region 状态机联动

        private void OnStateChanged(object? sender, string state)
        {
            ExecuteOnUIThread(() =>
            {
                _currentStateName = state;
                this.RaisePropertyChanged(nameof(StateText));
                this.RaisePropertyChanged(nameof(CurrentStateName));
                this.RaisePropertyChanged(nameof(IsTesting));

                // 按模块映射的通用阶段联动（主页不认识具体状态常量）
                switch (_context.GetPhase(state))
                {
                    case RuntimePhase.BarcodeCheck:
                        // 序列号校验阶段进入（清空待校验）：刷新本轮序列号显示
                        RefreshSerialInfo();
                        break;

                    case RuntimePhase.RunForward:
                        // 新一轮测试开始：卡片置"测试中"、总结果复位、启动已用时间计时
                        DcCard.SetTesting();
                        IrCard.SetTesting();
                        OverallIsOk = null;
                        UpdateOverallResultVisual();
                        StartElapsedTimer();
                        break;

                    case RuntimePhase.Completed:
                        // 结果就绪：刷新卡片与总结果，停止计时，触发持久化保存链路
                        ApplyResult();
                        StopElapsedTimer();
                        this.RaisePropertyChanged(nameof(ElapsedText));
                        _ = CaptureAndSaveAsync();
                        break;

                    case RuntimePhase.Idle:
                        // 中断回退（Testing → Wait 前置失败）：卡片从"测试中"恢复待机；
                        // 结果驻留清码（Completed → Wait）卡片与总结果保留不动
                        DcCard.RecoverFromInterruptedTest();
                        IrCard.RecoverFromInterruptedTest();
                        StopElapsedTimer();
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

        /// <summary>序列号变更回调（状态机后台轮询线程触发）：切回 UI 线程刷新信息卡片</summary>
        private void OnSerialNumberChanged(object? sender, EventArgs e)
            => ExecuteOnUIThread(RefreshSerialInfo);

        /// <summary>
        /// 步骤结果集更新回调（等待循环后台线程触发）：测试中把各步骤实测值按模式
        /// 匹配刷到对应卡片（占位字段由卡片保持现显示）；完成路径的终态显示仍由
        /// Completed 阶段 ApplyResult 统一写入，此处不越权。
        /// </summary>
        private void OnStepResultsUpdated(object? sender, EventArgs e)
        {
            IReadOnlyList<HipotStepResult> steps = _context.StepResults;
            ExecuteOnUIThread(() =>
            {
                if (!IsTesting)
                {
                    return;
                }

                foreach (HipotStepResult step in steps)
                {
                    if (HipotTestResponseParser.IsIrMode(step.Mode))
                    {
                        IrCard.ApplyLiveStep(step);
                    }
                    else if (HipotTestResponseParser.IsDcMode(step.Mode))
                    {
                        DcCard.ApplyLiveStep(step);
                    }
                }
            });
        }

        private void RefreshSerialInfo()
        {
            string serial = _context.StationCode;
            CurrentSerialText = string.IsNullOrEmpty(serial) ? "-" : serial;
        }

        /// <summary>按本轮合成结果刷新两张卡片与总结果（Completed 阶段触发）</summary>
        private void ApplyResult()
        {
            GraphExecutionResult? result = _context.CurrentResult;
            if (result is null)
            {
                return;
            }

            DcCard.ApplyResult(result);
            IrCard.ApplyResult(result);
            OverallIsOk = result.OverallOk;
            UpdateOverallResultVisual();
        }

        #endregion

        #region 已用时间计时

        private void StartElapsedTimer()
        {
            this.RaisePropertyChanged(nameof(ElapsedText));
            if (!_elapsedTimer.IsEnabled)
            {
                _elapsedTimer.Start();
            }
        }

        private void StopElapsedTimer()
        {
            if (_elapsedTimer.IsEnabled)
            {
                _elapsedTimer.Stop();
            }
        }

        private void OnElapsedTimerTick(object? sender, EventArgs e)
            => this.RaisePropertyChanged(nameof(ElapsedText));

        #endregion

        #region 保存链路（照抄共享主页同源模式，模块内自持）

        /// <summary>
        /// 保存本次测试结果（DB 总保存 + 开关控制的文件落盘 + 落库成功后上传旁路）。
        /// 无图表：截图恒为 null；全链路异常隔离，不打断测试流程。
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
                // 需求2：先请模块产出上传编排（无贡献/异常 → null，装配器按全量装配，行为与改造前一致）。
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
                AppLogger.Error($"工位 {StationName} 测试数据保存失败：{ex.Message}", ex, "HipotTest", category: LogCategory.Data);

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
                    this.RaisePropertyChanged(nameof(ElapsedText));
                    DcCard.RefreshTexts();
                    IrCard.RefreshTexts();
                });
            }
        }

        private void OnProfilesChanged(object? sender, EventArgs e)
        {
            ExecuteOnUIThread(RefreshProfiles);
        }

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
                // 档案内容保存后内存缓存实例已整体替换，重载上下文引用
                _context.Profile = _profileManager.GetProfile(_selectedProfile);
            }

            _profiles = profiles;
            this.RaisePropertyChanged(nameof(Profiles));
        }

        #endregion

        /// <summary>
        /// 退订外部事件（状态机/语言管理器/档案管理器）并停止计时器，
        /// 由宿主在重建工位列表前调用，防止事件泄漏。
        /// </summary>
        public void Dispose()
        {
            _elapsedTimer.Stop();
            _elapsedTimer.Tick -= OnElapsedTimerTick;
            _context.StateMachine.StateChanged -= OnStateChanged;
            _context.StateMachine.Faulted -= OnStateMachineFaulted;
            _context.SerialNumberChanged -= OnSerialNumberChanged;
            _context.StepResultsUpdated -= OnStepResultsUpdated;
            LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
            _profileManager.ProfilesChanged -= OnProfilesChanged;
        }
    }
}
