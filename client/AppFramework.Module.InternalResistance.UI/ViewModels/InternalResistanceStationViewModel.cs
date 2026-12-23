// ============================================================================
//  文件：InternalResistanceStationViewModel.cs
//  说明：内腔电阻测试模块自定义工位主页 ViewModel。
//        布局：上方工位名/状态徽标/手动条码/开始测试，下方每启用子站一张结果卡片。
//        行为：
//        - 手动条码既作 PLC 条码为空时的兜底，也可点「开始测试」无 PLC 手动启动（台架校验仪表）；
//        - SubStationCompleted 在状态机线程触发：卡片刷新切回 UI 线程，落库/上传
//          逐子站独立执行（每侧一条历史记录，不跨侧去重）；
//        - 已接受的保存/上传任务由生命周期跟踪，Dispose 拒绝新结果并无超时排空；
//        - 保存链路照抄共享主页同源模式：持久化上下文 → ITestResultPersistenceService
//          → （落库成功后）上传组装/调度派发；持久化与上传链路零改动；
//        - 状态机/结果/语言/档案变更订阅与共享页同语义。
// ============================================================================

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.InternalResistance.UI.ViewModels;

/// <summary>
/// 内腔电阻工位主页 ViewModel。由模块描述符经组合根解析共享依赖构造，
/// 宿主 HomeView 的 ContentControl 按本类型经隐式模板渲染 <c>InternalResistanceStationView</c>。
/// 工位运行时为强类型 <see cref="InternalResistanceContext"/>（描述符创建时保证）。
/// </summary>
public sealed class InternalResistanceStationViewModel : ViewModelBase, IDisposable
{
    /// <summary>日志来源（保存链路失败留痕）</summary>
    private const string LogSource = "InternalResistance";

    private readonly InternalResistanceContext _context;
    private readonly IProfileManager _profileManager;
    private readonly IConfigManager _configManager;
    private readonly ITestResultPersistenceService _persistenceService;
    private readonly INotificationService _notification;
    private readonly SysSharedResources _sysSharedResources;
    private readonly ResultUploadPayloadAssembler? _uploadAssembler;
    private readonly ResultUploadDispatcher? _uploadDispatcher;
    private readonly UploadPlanProvider? _uploadPlanProvider;
    private IReadOnlyList<string> _profiles = [string.Empty];
    private string _selectedProfile = string.Empty;
    private readonly List<InternalResistanceSubStationCardViewModel> _cards = [];
    private readonly object _lifecycleLock = new();
    private readonly HashSet<Task> _pendingSaves = [];
    private bool _disposed;
    private Task _drainTask = Task.CompletedTask;

    /// <param name="context">本工位内腔电阻上下文（状态机/子站配置/仪器解析）</param>
    /// <param name="profileManager">档案管理器（档案保存后重载上下文档案实例）</param>
    /// <param name="configManager">配置管理器（档案选择持久化到 StationSettings）</param>
    /// <param name="persistenceService">测试结果持久化服务（DB 总保存 + 开关控制的文件落盘）</param>
    /// <param name="notification">界面通知服务（保存失败/入库失败告警卡片）</param>
    /// <param name="sysSharedResources">共享资源（当前登录用户名）</param>
    /// <param name="uploadAssembler">上传组装器（可选旁路，未注册容器时为 null）</param>
    /// <param name="uploadDispatcher">上传调度器（可选旁路，未注册容器时为 null）</param>
    /// <param name="uploadPlanProvider">模块上传编排解析器（未注册容器时为 null = 全量上传）</param>
    public InternalResistanceStationViewModel(
        InternalResistanceContext context,
        IProfileManager profileManager,
        IConfigManager configManager,
        ITestResultPersistenceService persistenceService,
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
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _sysSharedResources = sysSharedResources ?? throw new ArgumentNullException(nameof(sysSharedResources));
        _uploadAssembler = uploadAssembler;
        _uploadDispatcher = uploadDispatcher;
        _uploadPlanProvider = uploadPlanProvider;

        _profiles =
        [
            string.Empty,
            .. profileManager.GetProfileNamesByModule(context.ModuleId).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
        ];
        _selectedProfile = _profiles.Contains(context.ProfileName) ? context.ProfileName : string.Empty;

        // 结果卡片：每启用子站一张（子站集合来自工位段，改动在工位设置面板保存后重新装配工位时生效）
        foreach (InternalResistanceSubStation subStation in context.StationSettings.SubStations.Where(s => s.Enabled))
        {
            InternalResistanceSubStationCardViewModel card = new(subStation.Name);
            _cards.Add(card);
            Cards.Add(card);
        }

        Cards.CollectionChanged += OnCardsChanged;

        // 状态机线程 → UI 线程（事件回调在状态机线程执行）
        _context.SubStationCompleted += OnSubStationCompleted;
        _context.ErrorReported += OnErrorReported;
        _context.StateMachine.StateChanged += OnStateChanged;
        _context.ResultUpdated += OnResultUpdated;

        // 语言切换刷新状态徽标文本；档案保存后重载上下文档案实例（限值/精度即时生效）
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        _profileManager.ProfilesChanged += OnProfilesChanged;

        RefreshPlaceholders();
        StartCommand = ReactiveCommand.CreateFromTask(StartAsync,
            this.WhenAnyValue(vm => vm.IsTesting, vm => vm.ManualBarcode, vm => vm.SelectedProfile,
                (testing, barcode, profile) => !testing && !string.IsNullOrWhiteSpace(barcode) && !string.IsNullOrWhiteSpace(profile)));
    }

    #region 工位与状态信息

    /// <summary>工位名称（全局唯一）</summary>
    public string StationName => _context.StationName;

    /// <summary>工位号文本（视图显示为 "#N"）</summary>
    public string StationNumberText => _context.StationNumber.ToString(CultureInfo.InvariantCulture);

    /// <summary>本地化状态文本（待机/测试中）</summary>
    public string StateText => _context.IsTesting
        ? LanguageManager.Instance["IR_StateTesting"]
        : LanguageManager.Instance["IR_StateWait"];

    /// <summary>测试进行中（视图据此禁用条码输入）</summary>
    public bool IsTesting => _context.IsTesting;

    #endregion

    #region 档案选择

    public IReadOnlyList<string> Profiles => _profiles;

    public string SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            string profileName = value ?? string.Empty;
            string old = _selectedProfile;
            this.RaiseAndSetIfChanged(ref _selectedProfile, profileName);
            if (profileName == old)
            {
                return;
            }

            _context.ProfileName = profileName;
            _context.Profile = profileName.Length == 0
                ? null
                : _profileManager.GetProfile(profileName);
            RefreshPlaceholders();
            PersistProfileSelection(profileName);
            _ = _context.ApplySelectedProfileAsync(force: true);
        }
    }

    #endregion

    #region 手动条码兜底

    private string _manualBarcode = string.Empty;

    /// <summary>手动输入的条码，仅在 PLC 条码为空时作为兜底。</summary>
    public string ManualBarcode
    {
        get => _manualBarcode;
        set
        {
            this.RaiseAndSetIfChanged(ref _manualBarcode, value);
            _context.SetPendingBarcode(value?.Trim() ?? string.Empty);
        }
    }

    /// <summary>手动启动（无 PLC 台架调试）：用主页手动条码启动全部启用子站。</summary>
    public ReactiveCommand<RxVoid, RxVoid> StartCommand { get; }

    private async Task StartAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedProfile))
        {
            _notification.RaiseCard(
                key: $"IR_START|{StationName}|PROFILE",
                level: AppMessageLevel.Error,
                title: StationName,
                message: LanguageManager.Instance["RT_StartNoProfile"],
                ack: true,
                sticky: true);
            return;
        }
        try
        {
            _context.SetPendingBarcode(ManualBarcode.Trim());
            await _context.StartFromIdleAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[{StationName}] 手动启动失败：{ex.Message}",
                LogSource, category: LogCategory.Test);
            _notification.RaiseCard(
                key: $"IR_START|{StationName}",
                level: AppMessageLevel.Error,
                title: StationName,
                message: ex.Message,
                ack: true,
                sticky: true);
        }
    }

    #endregion

    #region 子站结果卡片

    /// <summary>结果卡片集合（视图经 ItemsControl + 隐式双卡布局渲染）</summary>
    public ObservableCollection<InternalResistanceSubStationCardViewModel> Cards { get; } = [];

    public int CardColumns => Cards.Count <= 1 ? 1 : 2;

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        this.RaisePropertyChanged(nameof(CardColumns));

    private void RefreshPlaceholders()
    {
        InternalResistanceProfileSection? profile = _context.Profile?.ModuleSection as InternalResistanceProfileSection;
        int? decimalPlaces = _context.Profile?.EffectiveSavedValueDecimalPlaces;
        foreach (InternalResistanceSubStationCardViewModel card in _cards)
        {
            InternalResistanceSubStation? sub = _context.StationSettings.SubStations.FirstOrDefault(s =>
                string.Equals(s.Name, card.Name, StringComparison.Ordinal));
            card.ShowPlaceholders(profile, 1, int.MaxValue, decimalPlaces);
        }
    }

    /// <summary>子站完成回调（状态机线程）：接受结果后更新卡片，并跟踪保存/上传至完成。</summary>
    private void OnSubStationCompleted(object? sender, InternalResistanceSubStationCompletedEventArgs e)
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            ExecuteOnUIThread(() =>
            {
                InternalResistanceSubStationCardViewModel? card = _cards.FirstOrDefault(
                    c => string.Equals(c.Name, e.SubStationName, StringComparison.Ordinal));
                card?.UpdateResult(e.Result, _context.Profile?.EffectiveSavedValueDecimalPlaces);
            });

            Task saveTask = SaveAndUploadAsync(e);
            _pendingSaves.Add(saveTask);
            _ = saveTask.ContinueWith(
                completed =>
                {
                    lock (_lifecycleLock)
                    {
                        _pendingSaves.Remove(completed);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private void OnErrorReported(object? sender, StationErrorEventArgs e) =>
        ExecuteOnUIThread(() => _notification.RaiseCard(
            key: $"IR_ERROR|{StationName}|{e.Message}",
            level: AppMessageLevel.Error,
            title: StationName,
            message: e.Message,
            ack: true,
            sticky: true));

    #endregion

    #region 保存链路（照抄共享主页同源模式，模块内自持）

    /// <summary>
    /// 保存单个子站的本轮结果（DB 总保存 + 开关控制的文件落盘 + 落库成功后上传旁路）。
    /// 无图表：截图恒为 null；全链路异常隔离，不打断测试流程；
    /// 每子站一条记录，告警卡片键含子站名与条码，不跨侧去重。
    /// </summary>
    private async Task SaveAndUploadAsync(InternalResistanceSubStationCompletedEventArgs e)
    {
        try
        {
            TestResultPersistenceContext persistenceContext = new()
            {
                StationNumber = _context.StationNumber,
                StationName = _context.StationName,
                SerialNumber = e.SerialNumber,
                ArchiveName = _context.ProfileName,
                StartedAt = e.StartedAt,
                FinishedAt = e.FinishedAt,
                ExecutionResult = e.Graph,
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
                    key: $"IR_SAVE|{_context.StationName}|{e.SubStationName}|{e.SerialNumber}",
                    level: AppMessageLevel.Error,
                    title: _context.StationName,
                    message: message,
                    ack: true,
                    sticky: true);
            }

            // 入库失败 → 工位级告警（数据已进 Spool，等待自动补传）
            if (!saveResult.DatabaseSaved)
            {
                _notification.RaiseCard(
                    key: $"IR_DB|{_context.StationName}|{e.SubStationName}|{e.SerialNumber}",
                    level: AppMessageLevel.Error,
                    title: _context.StationName,
                    message: $"入库失败，数据已写入 Spool 等待自动补传 (SN={saveResult.SerialNumber ?? "无"})",
                    ack: true,
                    sticky: true);
            }

            // 落库成功后触发结果上传（保证上传内容一定已持久化）。
            // 先请模块产出上传编排（无贡献/异常 → null，装配器按全量装配）；
            // 调度器内部逐通道隔离异常，本任务持续跟踪到上传调度完成。
            if (saveResult.DatabaseSaved && _uploadAssembler is not null && _uploadDispatcher is not null)
            {
                UploadPlan? uploadPlan = _uploadPlanProvider?.Build(persistenceContext, e.Graph);
                TestResultUploadPayload? uploadPayload = _uploadAssembler.Assemble(persistenceContext, uploadPlan);
                if (uploadPayload is not null)
                {
                    ResultUploadDispatcher dispatcher = _uploadDispatcher;
                    await dispatcher.DispatchAsync(uploadPayload).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error(
                $"工位 {_context.StationName} 子站 {e.SubStationName} 测试数据保存失败：{ex.Message}",
                ex,
                LogSource,
                category: LogCategory.Data);

            // 兜底：保存流程整体异常也按落盘失败归类上报粘滞卡片
            FileSaveFailureKind fallbackKind = FileSaveExceptionClassifier.Classify(ex);
            _notification.RaiseCard(
                key: $"IR_SAVE|{_context.StationName}|{e.SubStationName}|{e.SerialNumber}",
                level: AppMessageLevel.Error,
                title: _context.StationName,
                message: LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                    + FileSaveExceptionClassifier.LocalizedMessage(fallbackKind),
                ack: true,
                sticky: true);
        }
    }

    #endregion

    #region 状态与语言联动

    private void OnStateChanged(object? sender, string e)
        => ExecuteOnUIThread(() =>
        {
            if (_context.IsTesting)
            {
                RefreshPlaceholders();
            }
            this.RaisePropertyChanged(nameof(StateText));
            this.RaisePropertyChanged(nameof(IsTesting));
        });

    private void OnResultUpdated(object? sender, EventArgs e)
        => ExecuteOnUIThread(() => this.RaisePropertyChanged(nameof(StateText)));

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "item[]")
        {
            return;
        }

        ExecuteOnUIThread(() => this.RaisePropertyChanged(nameof(StateText)));
    }

    private void OnProfilesChanged(object? sender, EventArgs e) => ExecuteOnUIThread(RefreshProfiles);

    private void RefreshProfiles()
    {
        List<string> profiles =
        [
            string.Empty,
            .. _profileManager.GetProfileNamesByModule(_context.ModuleId).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
        ];

        if (_selectedProfile.Length > 0 && !profiles.Contains(_selectedProfile))
        {
            SelectedProfile = string.Empty;
        }
        else if (_selectedProfile.Length > 0)
        {
            _context.Profile = _profileManager.GetProfile(_selectedProfile);
            _ = _context.ApplySelectedProfileAsync(force: true);
        }

        _profiles = profiles;
        this.RaisePropertyChanged(nameof(Profiles));
        RefreshPlaceholders();
    }

    #endregion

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
            AppLogger.Error($"工位 {StationName} 档案选择持久化失败：{ex.Message}", ex, "InternalResistance", category: LogCategory.Config);
        }
    }

    private static StationHardwareConfig? FindStationConfig(
        IReadOnlyList<StationHardwareConfig> stations, string stationName)
        => stations.FirstOrDefault(s =>
            string.Equals(s.StationName, stationName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 原子拒绝新结果并退订外部事件，然后无超时等待所有已接受的保存/上传任务完成。
    /// 重复调用共享同一排空任务，不重复退订或保存。
    /// </summary>
    public void Dispose()
    {
        Task drainTask;
        lock (_lifecycleLock)
        {
            if (!_disposed)
            {
                _disposed = true;
                Cards.CollectionChanged -= OnCardsChanged;
                _context.SubStationCompleted -= OnSubStationCompleted;
                _context.ErrorReported -= OnErrorReported;
                _context.StateMachine.StateChanged -= OnStateChanged;
                _context.ResultUpdated -= OnResultUpdated;
                _profileManager.ProfilesChanged -= OnProfilesChanged;
                LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
                _drainTask = Task.WhenAll(_pendingSaves);
            }

            drainTask = _drainTask;
        }

        drainTask.GetAwaiter().GetResult();
    }
}
