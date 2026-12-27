using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor;

public sealed class RightWiperContext : IStationRuntime, IAndroidBoardBinding, IHardwareAlarmProvider, IStartSignalAutoScan, IScanStepHost
{
    public const string ModuleIdValue = "RightWiperMotor";
    public const string VisionModuleIdValue = "RightWiperVision";

    private readonly string _moduleId;
    private readonly IBoardCommunicationClient _board;
    // 自动化测试、设备调试与同设备的通用 ADB 页共用主板命令闸；只抢闸、不排队。
    private readonly AndroidBoardCommandGate _boardGate;
    private int _debugBoardCommandActive;
    private RightWiperStationSection _stationSection;
    private IPlcClient _plcClient;
    private IPlcAddressTable? _addressTable;
    private string? _pendingBarcode;
    private IPreemptiveClaimSource? _preemptiveClaimSource;
    private bool _preemptiveScanSignaled;
    private bool _startSignalHigh;
    private string? _pendingWaitErrorMessage;

    public RightWiperContext(
        int stationNumber,
        string stationName,
        string profileName,
        IPlcClient plcClient,
        IBoardCommunicationClient board,
        RightWiperStationSection? stationSection = null,
        AndroidBoardCommandGate? boardCommandGate = null,
        string? moduleId = null,
        IScanExternalValidation? externalValidation = null,
        IRetestLimitGate? retestLimitGate = null)
    {
        _moduleId = string.IsNullOrWhiteSpace(moduleId) ? ModuleIdValue : moduleId;
        ExternalValidation = externalValidation;
        RetestLimitGate = retestLimitGate;
        StationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName;
        _plcClient = plcClient ?? throw new ArgumentNullException(nameof(plcClient));
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _boardGate = boardCommandGate ?? new AndroidBoardCommandGate();
        _stationSection = stationSection ?? new RightWiperStationSection();
        Addresses = RightWiperPlcAddresses.CreateForStation(stationNumber);
        StateMachine = StateMachineBuilder.Create(stationName)
            .AddState(new WaitState(this))
            .AddState(new ScanCheckState(this))
            .AddState(new RunningState(this))
            .AddState(new CompletedState(this))
            .AddTransition("Wait.Start", RightWiperStates.Wait, RightWiperStates.Running, RightWiperEvents.Start, _ => !string.IsNullOrWhiteSpace(SerialNumber))
            .AddTransition("Wait.ScanCheck", RightWiperStates.Wait, RightWiperStates.ScanCheck, RightWiperEvents.ScanCheck)
            .AddTransition("ScanCheck.Start", RightWiperStates.ScanCheck, RightWiperStates.Running, RightWiperEvents.Start, _ => !string.IsNullOrWhiteSpace(SerialNumber))
            .AddTransition("ScanCheck.Reset", RightWiperStates.ScanCheck, RightWiperStates.Wait, RightWiperEvents.Reset)
            .AddTransition("Running.Completed", RightWiperStates.Running, RightWiperStates.Completed, RightWiperEvents.Completed)
            .AddTransition("Completed.Reset", RightWiperStates.Completed, RightWiperStates.Wait, RightWiperEvents.Reset)
            .Build();
        StateMachine.StateChanged += OnStateMachineStateChanged;
    }

    public string ModuleId => _moduleId;

    public string StationName { get; }

    public int StationNumber { get; }

    public string ProfileName { get; set; }

    public TestProfile? Profile { get; set; }

    /// <summary>外部准入校验（按模块声明端点执行，如 MES 过漏站）；null = 仅本地档案规则。</summary>
    public IScanExternalValidation? ExternalValidation { get; }

    /// <summary>重测限制闸口（组合根注入）；null = 未接入，扫码校验不做重测限制判定。</summary>
    public IRetestLimitGate? RetestLimitGate { get; }

    public object? ModuleProfileSection => Profile?.ModuleSection;

    public IRightWiperProfileSection? ProfileSection => Profile?.ModuleSection as IRightWiperProfileSection;

    public RightWiperStationSection StationSection
    {
        get => _stationSection;
        set => _stationSection = value ?? throw new ArgumentNullException(nameof(value));
    }

    public RightWiperPlcAddresses Addresses { get; }

    public IPlcAddressTable? AddressTable
    {
        get => _addressTable;
        set
        {
            if (value is null)
            {
                return;
            }

            _addressTable = value;
            _plcClient = new PlcAccessGuard(_plcClient, value);
        }
    }

    public IPlcClient PlcClient => _plcClient;

    /// <summary>当前安卓板卡；未绑定时为空。</summary>
    public IAndroidBoardDevice? AndroidDevice
    {
        get => _androidDevice;
        set
        {
            if (ReferenceEquals(_androidDevice, value))
            {
                return;
            }

            _androidDevice = value;
            AndroidDeviceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private IAndroidBoardDevice? _androidDevice;

    /// <summary>安卓板卡实例被热重载替换时触发（UI 需重挂状态订阅）。</summary>
    public event EventHandler? AndroidDeviceChanged;

    public IStateMachine StateMachine { get; }

    public bool IsIdle => StateMachine.Status == MachineStatus.Running
                          && StateMachine.CurrentState == RightWiperStates.Wait;

    public bool IsTesting => StateMachine.CurrentState == RightWiperStates.Running;

    /// <summary>调试或同设备通用 ADB 命令是否正占用主板（不含命令结束后的界面冷却）。</summary>
    public bool IsBoardBusy => Volatile.Read(ref _debugBoardCommandActive) != 0 || _boardGate.IsBusy;

    /// <summary>是否允许手动调试命令；测试与调试主板操作互斥且均不排队。</summary>
    public bool CanRunBoardDebug => !IsTesting && !IsBoardBusy;

    public string StationCode => SerialNumber;

    public string CurrentStateDisplayName => StateMachine.CurrentState switch
    {
        RightWiperStates.Wait => LanguageManager.Instance["RW_StateWait"],
        RightWiperStates.ScanCheck => LanguageManager.Instance["RW_StateScanCheck"],
        RightWiperStates.Running => LanguageManager.Instance["RW_StateRunning"],
        RightWiperStates.Completed => LanguageManager.Instance["RW_StateCompleted"],
        _ => StateMachine.CurrentState,
    };

    public GraphExecutionResult? CurrentResult { get; private set; }

    public bool HandlesResultPersistence => true;

    public RightWiperTestSnapshot? CurrentSnapshot { get; private set; }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            _errorMessage = value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                ErrorReported?.Invoke(this, new StationErrorEventArgs(StationName, StationNumber, value, requiresUnlock: true));
            }
        }
    }

    private string? _errorMessage;

    public DateTime? TestStartedAt { get; private set; }

    public DateTime? TestFinishedAt { get; private set; }

    public string SerialNumber
    {
        get => _serialNumber;
        private set
        {
            if (_serialNumber == value)
            {
                return;
            }

            _serialNumber = value;
            SerialNumberChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private string _serialNumber = string.Empty;

    public int ScanTimeoutMs { get; set; }

    /// <summary>
    /// 启动信号驱动自动扫码开关：由扫码路由在配置装载/保存点按绑定枪的自动扫码配置写入。
    /// 开启时，收到 PLC 启动信号且本地无码则进入等待扫码态；本地已有手动码时直接开始、不触发扫码。
    /// </summary>
    public bool AutoScanOnStart { get; set; }

    public Func<RightWiperTestSnapshot, Task>? ResultCompletedHandler { get; set; }

    public event EventHandler? ResultUpdated;

    public event EventHandler? SerialNumberChanged;

    public event EventHandler<RightWiperProgressEventArgs>? ProgressReported;

    /// <summary>单项测试结果采集判定后即时上报（供主页表格实时显示）。</summary>
    public event EventHandler<RightWiperNumericResultEventArgs>? NumericResultReported;

    public event EventHandler<StationErrorEventArgs>? ErrorReported;

    public void ReportProgress(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        ProgressReported?.Invoke(this, new RightWiperProgressEventArgs(message, DateTime.Now));
    }

    public void ReportNumericResult(RightWiperNumericTestResult result)
        => NumericResultReported?.Invoke(this, new RightWiperNumericResultEventArgs(result));

    public RuntimePhase GetPhase(string stateName) => stateName switch
    {
        RightWiperStates.Wait => RuntimePhase.Idle,
        RightWiperStates.ScanCheck => RuntimePhase.BarcodeCheck,
        RightWiperStates.Running => RuntimePhase.RunForward,
        RightWiperStates.Completed => RuntimePhase.Completed,
        _ => RuntimePhase.Other,
    };

    public Task OnStationStartedAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public async Task PollIdleAsync(CancellationToken cancellationToken = default)
    {
        if (!IsIdle)
        {
            return;
        }

        bool hasLocalCode = !string.IsNullOrWhiteSpace(_pendingBarcode) || !string.IsNullOrWhiteSpace(SerialNumber);
        bool hasPreemptiveScan = _preemptiveClaimSource is not null && _preemptiveScanSignaled;
        if ((!hasLocalCode && !hasPreemptiveScan && !AutoScanOnStart) || !_plcClient.IsConnected)
        {
            return;
        }

        // 与老程序 StateStop/StateScan 一致：先收到 PLC 侧启动信号（Start=1），才消费已扫条码或触发自动扫码。
        ushort start = await _plcClient.ReadAsync<ushort>(Addresses.Start, cancellationToken).ConfigureAwait(false);
        if (start != 1)
        {
            Volatile.Write(ref _startSignalHigh, false);
            return;
        }

        // 自动扫码只在启动信号上升沿发起一轮，避免 PLC 保持高电平时超时后反复重扫；
        // 校验失败向 PLC 反馈 Start=0 后会复位启动沿锁存，下一次 PLC 启动信号（Start=1）即可开始新流程。
        bool risingEdge = !Volatile.Read(ref _startSignalHigh);
        Volatile.Write(ref _startSignalHigh, true);
        if (!risingEdge)
        {
            return;
        }

        string? pending = TakePendingBarcode();
        if (!string.IsNullOrWhiteSpace(pending))
        {
            SerialNumber = pending.Trim();
        }

        // 本地已有码（手动设置未清空/已扫入）：启动信号直接开始测试，不触发扫码枪。
        if (!string.IsNullOrWhiteSpace(SerialNumber))
        {
            if (await ValidateScannedSerialAsync(SerialNumber, cancellationToken).ConfigureAwait(false) is { } rejected)
            {
                RaiseErrorAsync(rejected.Reason);
                return;
            }

            await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (hasPreemptiveScan)
        {
            _preemptiveScanSignaled = false;
            string? claimed = await _preemptiveClaimSource!.ClaimAsync().ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(claimed))
            {
                SerialNumber = claimed.Trim();
                if (await ValidateScannedSerialAsync(SerialNumber, cancellationToken).ConfigureAwait(false) is { } rejected)
                {
                    RaiseErrorAsync(rejected.Reason);
                    return;
                }

                await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        // 本地无码且开启自动扫码：进入等待扫码态，由扫码路由触发扫码枪（成功即开始测试，超时回退待机）。
        if (AutoScanOnStart)
        {
            await StateMachine.TriggerEventAsync(RightWiperEvents.ScanCheck, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StartFromIdleAsync(CancellationToken cancellationToken = default)
    {
        if (!IsIdle)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SerialNumber) && !string.IsNullOrWhiteSpace(_pendingBarcode))
        {
            SerialNumber = _pendingBarcode.Trim();
        }

        if (!string.IsNullOrWhiteSpace(SerialNumber))
        {
            if (await ValidateScannedSerialAsync(SerialNumber, cancellationToken).ConfigureAwait(false) is { } rejected)
            {
                RaiseErrorAsync(rejected.Reason);
                return;
            }

            await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 扫码进入测试前的统一校验：先按档案序列号规则（空规则放行），再过重测限制闸口，
    /// 最后执行外部校验流水线（MES 等）。
    /// 校验不通过时清码、写 PLC Start=0（老程序 StateScan 语义：告知 PLC 不进入测试并回初始状态），
    /// 返回拒绝结果（含失败类型）；通过返回 null。
    /// </summary>
    internal async Task<ScanRejection?> ValidateScannedSerialAsync(string barcode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return new ScanRejection(LanguageManager.Instance["RW_Error_NoSerial"], ScanRejectKind.LocalRule);
        }

        string? ruleRejected = ValidateProfileCodeRule(barcode);
        if (ruleRejected is not null)
        {
            await RejectScannedSerialAsync(cancellationToken).ConfigureAwait(false);
            return new ScanRejection(ruleRejected, ScanRejectKind.LocalRule);
        }

        if (RetestLimitGate is { } retestLimitGate)
        {
            RetestLimitDecision decision = await retestLimitGate
                .EvaluateAsync(barcode, _moduleId, cancellationToken)
                .ConfigureAwait(false);
            if (!decision.IsAllowed)
            {
                await RejectScannedSerialAsync(cancellationToken).ConfigureAwait(false);
                return new ScanRejection(decision.Message ?? "已达重测限制", ScanRejectKind.RetestLimit);
            }
        }

        if (ExternalValidation is { } externalValidation)
        {
            string? rejection = await externalValidation
                .ValidateAsync(barcode, StationNumber, StationName, _moduleId, cancellationToken)
                .ConfigureAwait(false);
            if (rejection is not null)
            {
                await RejectScannedSerialAsync(cancellationToken).ConfigureAwait(false);
                return new ScanRejection(rejection, ScanRejectKind.OnlineValidation);
            }
        }

        return null;
    }

    private string? ValidateProfileCodeRule(string barcode)
    {
        string rule = Profile?.CodeRule ?? string.Empty;
        if (string.IsNullOrEmpty(rule))
        {
            return null;
        }

        try
        {
            return ProfileCodeRule.Matches(rule, Profile!.CodeRuleRegularExpressionEnable, barcode)
                ? null
                : string.Format(
                    LanguageManager.Instance["LOG_SequenceCheckFail"],
                    StationNumber,
                    barcode);
        }
        catch (ArgumentException ex)
        {
            AppLogger.Warn(
                $"[{StationName}] 档案序列号规则非法，已按不通过处理：{ex.Message}",
                "RightWiperMotor",
                category: LogCategory.Config);
            return string.Format(
                LanguageManager.Instance["LOG_SequenceCheckFail"],
                StationNumber,
                barcode);
        }
    }

    /// <summary>校验不通过：清码并告知 PLC 不进入测试（Start=0），与老程序 StateScan 的失败分支一致。</summary>
    private async Task RejectScannedSerialAsync(CancellationToken cancellationToken)
    {
        _pendingBarcode = null;
        SerialNumber = string.Empty;

        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await _plcClient.WriteAsync<ushort>(Addresses.Start, 0, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            AppLogger.Warn(
                $"[{StationName}] 扫码校验失败后通知 PLC 取消测试失败：{ex.Message}",
                "RightWiperMotor",
                category: LogCategory.Device);
        }
        finally
        {
            // 已向 PLC 反馈 Start=0 视为本次启动信号处理结束：复位启动沿锁存，
            // 等待下一次 PLC 启动信号，避免下一次 Start=1 被旧锁存误判为非上升沿而永远无法开测。
            Volatile.Write(ref _startSignalHigh, false);
        }
    }

    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(barcode);
        string normalized = barcode.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();

        // 扫码只挂起条码，不在空闲态直接开测：等 PLC 启动信号由 PollIdleAsync 消费（与老程序一致）。
        _pendingBarcode = normalized;
        if (IsIdle)
        {
            SerialNumber = normalized;
        }

        return Task.CompletedTask;
    }

    public async Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    {
        _pendingBarcode = null;

        if (StateMachine.CurrentState == RightWiperStates.ScanCheck)
        {
            SerialNumber = string.Empty;
            await StateMachine.TriggerEventAsync(RightWiperEvents.Reset, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!IsTesting)
        {
            SerialNumber = string.Empty;
        }
    }

    public void SetPendingBarcode(string barcode)
        => _pendingBarcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();

    /// <summary>取走挂起条码（原子清空）：等待扫码态/待机轮询消费。</summary>
    internal string? TakePendingBarcode() => Interlocked.Exchange(ref _pendingBarcode, null);

    int IScanStepHost.PollIntervalMs => 50;

    string? IScanStepHost.TakePendingBarcode() => TakePendingBarcode();

    void IScanStepHost.SetError(string? message) => ErrorMessage = message;

    string? IScanStepHost.ValidateProfileRule(string barcode) => ValidateProfileCodeRule(barcode);

    string IScanStepHost.FormatScanTimeoutMessage() => LanguageManager.Instance["RW_Log_ScanTimeout"];

    async Task<ScanStepOutcome> IScanStepHost.OnScanVerifiedAsync(string barcode, CancellationToken cancellationToken)
    {
        BindSerialNumber(barcode);
        await FireEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
        return ScanStepOutcome.Completed;
    }

    async Task IScanStepHost.OnScanRejectedAsync(string reason, ScanRejectKind? kind, bool isTimeout, CancellationToken cancellationToken)
    {
        if (isTimeout)
        {
            // 超时只回退待机，不写 PLC Start=0（与旧 StateScan 一致）。
            ReportProgress(reason);
            await FireEventAsync(RightWiperEvents.Reset, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RejectScannedSerialAsync(cancellationToken).ConfigureAwait(false);
        // 先登记提示文案再投递 Reset：状态机回到 Wait（Wait.OnEnter 清空 ErrorMessage）后，
        // 由 StateChanged 在后台触发阻塞式提示，确保流程先退出扫码态、不被弹窗卡住。
        Volatile.Write(ref _pendingWaitErrorMessage, reason);
        await FireEventAsync(RightWiperEvents.Reset, cancellationToken).ConfigureAwait(false);
    }

    private void OnStateMachineStateChanged(object? sender, string stateName)
    {
        if (stateName != RightWiperStates.Wait)
        {
            return;
        }

        string? message = Interlocked.Exchange(ref _pendingWaitErrorMessage, null);
        if (message is not null)
        {
            RaiseErrorAsync(message);
        }
    }

    /// <summary>
    /// 错误提示在独立后台任务触发：表现层桥接为阻塞式弹窗（ShowDialog），若在状态机事件循环
    /// 或待机轮询线程上同步触发，会把状态转换/轮询卡在弹窗上（扫码校验失败后退不出扫码态，
    /// 下一次扫码会被等待扫码态直接消费并开测）。这里只投递，不阻塞调用方。
    /// </summary>
    private void RaiseErrorAsync(string message)
    {
        _ = Task.Run(() =>
        {
            try
            {
                ErrorMessage = message;
            }
            catch (Exception ex)
            {
                AppLogger.Warn(
                    $"[{StationName}] 显示错误提示失败：{ex.Message}",
                    "RightWiperMotor",
                    category: LogCategory.Device);
            }
        });
    }

    /// <summary>绑定本轮序列号（等待扫码态消费到条码后调用）。</summary>
    internal void BindSerialNumber(string serialNumber) => SerialNumber = serialNumber;

    public Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        _preemptiveScanSignaled = true;
        return Task.CompletedTask;
    }

    public Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        _preemptiveScanSignaled = false;
        _pendingBarcode = null;
        return Task.CompletedTask;
    }

    public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source)
        => _preemptiveClaimSource = source;

    public bool IsScanAwaitingState(string stateName)
        => stateName == RightWiperStates.ScanCheck;

    public async Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default)
    {
        if (StateMachine.CurrentState == RightWiperStates.ScanCheck)
        {
            _pendingBarcode = null;
            SerialNumber = string.Empty;
            await StateMachine.TriggerEventAsync(RightWiperEvents.Reset, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (IsIdle)
        {
            _pendingBarcode = null;
            SerialNumber = string.Empty;
        }
    }

    public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves() => [];

    /// <summary>
    /// 向框架硬件报警检测服务声明 PLC 报警位：高电平（=1）为报警成立，保持期间每轮续期卡片、
    /// 清除时由框架收卡（与老程序报警弹窗一致）。该位为字寄存器，按 Word 读取。
    /// </summary>
    public IReadOnlyList<HardwareAlarmPoint> GetHardwareAlarmPoints()
    {
        RightWiperPlcAddresses a = Addresses;
        return
        [
            new HardwareAlarmPoint(nameof(a.Alarm), a.Alarm, HwAlarmLevel.Error, "PLC报警", HwAlarmTrigger.HighLevel, HwAlarmReadKind.Word),
        ];
    }

    public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public void RebindCollector(StationCollectorBinding binding)
    {
    }

    public void RebindPlc(IPlcClient plc, int stationNumber)
    {
        _plcClient = _addressTable is null
            ? plc ?? throw new ArgumentNullException(nameof(plc))
            : new PlcAccessGuard(plc ?? throw new ArgumentNullException(nameof(plc)), _addressTable);
    }

    /// <inheritdoc />
    public void RebindAndroidBoardDevice(IAndroidBoardDevice? device)
    {
        AndroidDevice = device;
        if (_board is AdbDjiBoardClient adbBoard)
        {
            adbBoard.Rebind(device);
        }
    }

    /// <summary>
    /// 手动调试主板操作的安全入口。零等待抢闸，测试中、已有调试命令或测试已抢闸时立即拒绝；
    /// 不向调用方暴露可变板卡引用，并与整个测试流程共用 <see cref="_boardGate"/>。
    /// </summary>
    public async Task<T> ExecuteBoardDebugAsync<T>(
        Func<IBoardCommunicationClient, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsTesting || IsBoardBusy || !_boardGate.TryEnter())
        {
            throw new InvalidOperationException(LanguageManager.Instance["RW_Error_BoardBusyDebug"]);
        }

        try
        {
            // 抢闸后再次检查，堵住测试恰好在本方法检查之后进入 Running 的竞态。
            if (IsTesting)
            {
                throw new InvalidOperationException(LanguageManager.Instance["RW_Error_TestRunningDebug"]);
            }

            Volatile.Write(ref _debugBoardCommandActive, 1);
            return await operation(_board, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _debugBoardCommandActive, 0);
            _boardGate.Release();
        }
    }

    /// <summary>无返回值调试命令的安全重载。</summary>
    public Task ExecuteBoardDebugAsync(
        Func<IBoardCommunicationClient, CancellationToken, Task> operation,
        CancellationToken cancellationToken = default)
        => ExecuteBoardDebugAsync(async (board, token) =>
        {
            await operation(board, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    internal async Task<RightWiperTestSnapshot> RunTestAsync(string serialNumber, CancellationToken cancellationToken)
    {
        // 不等待调试命令结束，避免测试排队后突然抢占；拒绝由状态机按测试失败收尾。
        cancellationToken.ThrowIfCancellationRequested();
        if (!_boardGate.TryEnter())
        {
            throw new InvalidOperationException(LanguageManager.Instance["RW_Error_BoardBusyTest"]);
        }

        try
        {
            return await CreateEngine().RunAsync(serialNumber, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _boardGate.Release();
        }
    }

    internal void BeginTest()
    {
        ErrorMessage = null;
        TestStartedAt = DateTime.Now;
        TestFinishedAt = null;
    }

    /// <summary>
    /// 测试未能进入测试体（抢闸失败、档案缺失等）时构造一条未完成的失败快照，
    /// 让状态机按正常 NG 收尾，而不是把异常抛到状态机层造成 Running 永久卡死。
    /// </summary>
    internal RightWiperTestSnapshot RecordTestEntryFailure(string message)
    {
        DateTime now = DateTime.Now;
        return new RightWiperTestSnapshot(
            _moduleId,
            StationNumber,
            StationName,
            SerialNumber,
            ProfileName,
            TestStartedAt ?? now,
            now,
            Completed: false,
            OverallOk: false,
            Error: message,
            NumericResults: [],
            Messages: []);
    }

    internal void CompleteTest(RightWiperTestSnapshot snapshot)
    {
        CurrentSnapshot = snapshot;
        if (ProfileSection is { } profile)
        {
            CurrentResult = profile switch
            {
                RightWiperVisionProfileSection vision => RightWiperResultProjection.ToExecutionResult(snapshot, vision),
                RightWiperProfileSection height => RightWiperResultProjection.ToExecutionResult(snapshot, height),
                _ => null,
            };
        }

        TestFinishedAt = snapshot.FinishedAt;
        // 报警中止按老程序复位流程处理：不当作受控测试失败弹解锁，报警由框架右下角卡片呈现。
        ErrorMessage = snapshot.AlarmAborted ? null : snapshot.Error;
        ResultUpdated?.Invoke(this, EventArgs.Empty);
    }

    internal void ResetForWait()
    {
        _pendingBarcode = null;
        _preemptiveScanSignaled = false;
        SerialNumber = string.Empty;
        ErrorMessage = null;
    }

    internal IRightWiperTestEngine CreateEngine()
    {
        IRightWiperProfileSection section = ProfileSection
            ?? throw new InvalidOperationException(LanguageManager.Instance["RW_Error_NoProfile"]);
        return section switch
        {
            RightWiperVisionProfileSection vision => new RightWiperVisionTestEngine(
                _plcClient,
                _board,
                vision,
                _stationSection,
                Addresses,
                StationNumber,
                StationName,
                ProfileName,
                progress: ReportProgress,
                resultReported: ReportNumericResult),
            RightWiperProfileSection height => new RightWiperTestEngine(
                _plcClient,
                _board,
                height,
                _stationSection,
                Addresses,
                StationNumber,
                StationName,
                ProfileName,
                progress: ReportProgress,
                resultReported: ReportNumericResult),
            _ => throw new InvalidOperationException(LanguageManager.Instance["RW_Error_NoProfile"]),
        };
    }

    internal Task FireEventAsync(string eventName, CancellationToken cancellationToken = default)
        => StateMachine.TriggerEventAsync(eventName, cancellationToken);
}
