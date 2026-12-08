// ============================================================================
//  文件：HipotTestContext.cs
//  说明：绝缘耐压测试工位上下文（每工位独立实例，数据隔离）。
//        职责：
//        - 持有工位信息、测试档案、当前结果与步骤结果集
//        - 按工位绑定仪器名 + TypeId==TH9110 从硬件注册表解析仪表（未绑定/未命中回退首台并记日志），
//          测试期间订阅仪表「自动返回」数据帧（DataReceived）供测试状态消费
//        - 结果由 HipotTestResultComposer 从仪表步骤结果合成（无数据链图执行）
//        同时实现 IStationRuntime，供编排层/扫码路由/共享主页面向抽象消费。
//        现场无 PLC：PlcClient 恒为 null，抢占式扫码等 PLC 联动面降级为空实现。
// ============================================================================

using System.Collections.Concurrent;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.HipotTest.Models;
using AppFramework.Module.Integration;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.HipotTest;

/// <summary>
/// 绝缘耐压测试工位上下文。由 <see cref="HipotTestStateMachineFactory.CreateStationContext"/> 按工位创建
/// （经编排层的每工位 DI 状态容器以 Scoped 服务激活，G7-7 选项②），
/// 各状态类通过构造函数共享同一实例（数据天然隔离于其他工位）。
/// </summary>
public sealed class HipotTestContext : IStationRuntime, IScanStepHost
{
    /// <summary>本上下文所属测试模块 ID（运行时抽象与档案分区的归属键）</summary>
    public const string ModuleIdValue = "HipotTest";

    private readonly IHardwareRegistry _hardwareRegistry;
    private readonly object _stepResultsLock = new();

    // 测试期间的仪表自动返回帧缓冲（BeginCapture 订阅 → 测试状态逐帧消费）
    private readonly ConcurrentQueue<string> _capturedFrames = new();
    private IInstrumentDevice? _capturedInstrument;

    // 步骤结果集（测试状态收尾写入，Completed 合成消费）
    private List<HipotStepResult> _stepResults = [];

    private string? _pendingBarcode;
    private string? _serialNumber;
    private string? _errorMessage;
    private GraphExecutionResult? _currentResult;

    // 抢占式扫码（多工位共用一枪）：现场无 PLC，标记仅作接口语义完整性保留
    private volatile bool _preemptiveArmed;
    private IPreemptiveClaimSource? _preemptiveClaimSource;

    /// <param name="stationNumber">工位号（从 1 开始）</param>
    /// <param name="stationName">工位名称（状态机名称）</param>
    /// <param name="profileName">测试档案名称</param>
    /// <param name="instrumentName">工位绑定的仪器实例名（空 = 未绑定，解析时回退首台 TH9110）</param>
    /// <param name="hardwareRegistry">硬件注册表（按仪器类别与 TypeId 解析 TH9110）</param>
    public HipotTestContext(
        int stationNumber,
        string stationName,
        string profileName,
        string instrumentName,
        IHardwareRegistry hardwareRegistry)
    {
        ArgumentNullException.ThrowIfNull(hardwareRegistry);

        StationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName;
        InstrumentName = instrumentName ?? string.Empty;
        _hardwareRegistry = hardwareRegistry;
    }

    #region 工位与档案信息

    /// <summary>工位号（从 1 开始）</summary>
    public int StationNumber { get; }

    /// <summary>工位名称（与状态机同名）</summary>
    public string StationName { get; }

    /// <summary>当前测试档案名称（工位页面可切换，完成状态按此重载档案）</summary>
    public string ProfileName { get; set; }

    /// <summary>工位绑定的仪器实例名（空 = 未绑定；测试解析时回退首台 TH9110）</summary>
    public string InstrumentName { get; }

    /// <summary>当前测试档案（工厂创建时加载，完成状态刷新）</summary>
    public TestProfile? Profile { get; set; }

    /// <summary>
    /// 外部准入校验（组合根注入；null = 未接入集成层，序列号校验只走本地档案规则）。
    /// 端点选择由本模块描述符的绑定声明决定（Mes 过漏站 TestPermit193），由工厂在创建上下文时写入。
    /// </summary>
    public IScanExternalValidation? ExternalValidation { get; init; }

    /// <summary>重测限制闸口（组合根注入；null = 未接入，扫码校验不做重测限制判定）。</summary>
    public IRetestLimitGate? RetestLimitGate { get; init; }

    /// <summary>当前档案的绝缘耐压测试段（无段/未注册时为 null）</summary>
    public HipotTestProfileSection? RunSettings => Profile?.ModuleSection as HipotTestProfileSection;

    /// <summary>本次测试的数据链图执行结果（完成状态由结果合成器写入）；写入时触发 <see cref="ResultUpdated"/></summary>
    public GraphExecutionResult? CurrentResult
    {
        get => _currentResult;
        set
        {
            _currentResult = value;
            ResultUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>本次测试开始时间（触发指令发出时刻；测试完成后据此计算时长）</summary>
    public DateTime? TestStartedAt { get; set; }

    /// <summary>本次测试完成时间（结果收尾时刻；持久化保存按其落库与分目录）</summary>
    public DateTime? TestFinishedAt { get; set; }

    /// <summary>测试已用时长（未开始为 null；测试中实时递增，供主页显示已用时间）</summary>
    public TimeSpan? TestElapsed => TestStartedAt is DateTime started
        ? (TestFinishedAt ?? DateTime.Now) - started
        : null;

    /// <summary>错误信息（仪器不可用/触发失败/超时等）。非空写入即上报 <see cref="ErrorReported"/>
    /// （供组合根桥接居中弹窗）；设 null（各状态复位）不触发。</summary>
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

    /// <summary>步骤间轮询间隔(ms)（条码校验与测试等待循环共用）</summary>
    public int PollIntervalMs { get; set; } = 100;

    #endregion

    #region 仪表解析与帧捕获

    /// <summary>
    /// 按「工位绑定名 + TypeId=TH9110」从硬件注册表解析仪表：
    /// 绑定名非空 → 精确匹配（名称忽略大小写，类型已限定为 TH9110，构成双重校验）；
    /// 未绑定或未命中 → 回退首台 TH9110（多台时记警告）。无匹配返回 null。
    /// </summary>
    public IInstrumentDevice? ResolveInstrument()
    {
        IReadOnlyList<IInstrumentDevice> matches =
            InstrumentDeviceResolver.FindAllowed(_hardwareRegistry, HardwareDeviceTypes.TH9110);

        if (matches.Count == 0)
        {
            return null;
        }

        // 按工位绑定名精确匹配（未命中记警告后回退首台）
        if (InstrumentName.Length > 0)
        {
            IInstrumentDevice? bound = matches.FirstOrDefault(m =>
                string.Equals(m.Name, InstrumentName, StringComparison.OrdinalIgnoreCase));
            if (bound is not null)
            {
                return bound;
            }

            AppLogger.Warn(
                $"[{StationName}] 绑定的仪器「{InstrumentName}」不在 TH9110 注册表（或类型不符），回退首台「{matches[0].Name}」执行测试",
                "HipotTest", category: LogCategory.Test);
            return matches[0];
        }

        if (matches.Count > 1)
        {
            AppLogger.Warn(
                $"[{StationName}] 未绑定工位仪器且注册表发现 {matches.Count} 台 TH9110 仪器，按首台「{matches[0].Name}」执行测试",
                "HipotTest", category: LogCategory.Test);
        }

        return matches[0];
    }

    /// <summary>
    /// 开始捕获仪表主动返回帧：清空缓冲并订阅 <see cref="IInstrumentDevice.DataReceived"/>。
    /// 由测试状态在触发前调用；重复调用先退订旧仪器（幂等）。
    /// </summary>
    /// <param name="instrument">本次测试使用的仪表实例</param>
    public void BeginCapture(IInstrumentDevice instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);

        EndCapture();
        while (_capturedFrames.TryDequeue(out _))
        {
        }

        _capturedInstrument = instrument;
        instrument.DataReceived += OnInstrumentDataReceived;
    }

    /// <summary>结束捕获：退订仪表数据帧事件（幂等）。</summary>
    public void EndCapture()
    {
        IInstrumentDevice? instrument = _capturedInstrument;
        if (instrument is not null)
        {
            instrument.DataReceived -= OnInstrumentDataReceived;
            _capturedInstrument = null;
        }
    }

    /// <summary>取出一条捕获到的仪表返回帧（无帧返回 false）。</summary>
    public bool TryDequeueCapturedFrame(out string frame)
        => _capturedFrames.TryDequeue(out frame!);

    private void OnInstrumentDataReceived(object? sender, InstrumentDataReceivedEventArgs e)
        => _capturedFrames.Enqueue(e.Data);

    #endregion

    #region 步骤结果集

    /// <summary>
    /// 写入本轮测试的步骤结果集（等待循环中间帧实时刷新 + 收尾终写；Completed 由合成器消费）。
    /// 写入时触发 <see cref="StepResultsUpdated"/>（在锁外，订阅方可安全回读 <see cref="StepResults"/>）。
    /// </summary>
    public void SetStepResults(IReadOnlyList<HipotStepResult> results)
    {
        lock (_stepResultsLock)
        {
            _stepResults = [.. results];
        }

        StepResultsUpdated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 步骤结果集更新：测试等待循环收到状态帧/终帧合并后即刷（占位中间值也会到达），
    /// 供主页卡片测试中实时显示数值。触发在状态机后台线程，订阅方需自行切回 UI 线程。
    /// </summary>
    public event EventHandler? StepResultsUpdated;

    /// <summary>本轮测试的步骤结果集快照。</summary>
    public IReadOnlyList<HipotStepResult> StepResults
    {
        get
        {
            lock (_stepResultsLock)
            {
                return _stepResults;
            }
        }
    }

    #endregion

    #region 序列号处理

    /// <summary>校验通过的序列号（供结果记录与输出命名）</summary>
    public string? SerialNumber
    {
        get => _serialNumber;
        set
        {
            if (_serialNumber == value)
            {
                return;
            }

            _serialNumber = value;
            SerialNumberChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 序列号变更：进入校验状态清空（null）与校验通过写入时触发。
    /// 写入发生在校验状态的轮询里，订阅方需自行切回 UI 线程（实现 <see cref="IStationPresentation.SerialNumberChanged"/>）。
    /// </summary>
    public event EventHandler? SerialNumberChanged;

    /// <summary>
    /// 扫码等待超时(ms)；0 = 不限时（默认）。
    /// 开自动扫码时由扫码路由对齐为枪侧触发超时（两者共用一个时间），未开则保持默认值。
    /// </summary>
    public int ScanTimeoutMs { get; set; }

    /// <summary>写入挂起条码（扫码枪服务/UI 手动输入调用，校验状态消费）</summary>
    public void SetPendingBarcode(string barcode)
        => Volatile.Write(ref _pendingBarcode, barcode);

    /// <summary>窥视挂起条码（不消费）</summary>
    public string? PendingBarcode => Volatile.Read(ref _pendingBarcode);

    /// <summary>取走挂起条码（原子清空）</summary>
    public string? TakePendingBarcode()
        => Interlocked.Exchange(ref _pendingBarcode, null);

    #endregion

    #region 扫码工步宿主（IScanStepHost）

    void IScanStepHost.SetError(string? message) => ErrorMessage = message;

    string? IScanStepHost.ValidateProfileRule(string barcode) =>
        ScanCodeValidationService.MatchesProfileRule(
            barcode,
            RunSettings?.SerialNumberPattern,
            useRegex: true,
            StationName,
            ModuleIdValue)
            ? null
            : ScanCodeValidationService.FormatProfileRuleFailure(StationNumber, barcode);

    string IScanStepHost.FormatScanTimeoutMessage()
        => ScanCodeValidationService.FormatScanTimeout(StationNumber, ScanTimeoutMs);

    async Task<ScanStepOutcome> IScanStepHost.OnScanVerifiedAsync(string barcode, CancellationToken cancellationToken)
    {
        // 现场无 PLC：校验通过即记录序列号并直接进测试，无扫码标志回写与等闸门
        SerialNumber = barcode;
        await FireEventAsync(HipotTestEvents.ScanVerified).ConfigureAwait(false);
        return ScanStepOutcome.Completed;
    }

    async Task IScanStepHost.OnScanRejectedAsync(string reason, ScanRejectKind? kind, bool isTimeout, CancellationToken cancellationToken)
    {
        // 超时与校验拒绝同路径：记错误并回等待
        ErrorMessage = reason;
        await FireEventAsync(HipotTestEvents.ScanInvalid).ConfigureAwait(false);
    }

    #endregion

    #region 状态机引用（事件触发）

    /// <summary>所属状态机实例（工厂构建后注入，状态类借此触发转换事件）</summary>
    internal IStateMachine? Machine { get; private set; }

    internal void AttachMachine(IStateMachine machine)
    {
        Machine = machine;
    }

    /// <summary>向所属状态机投递触发事件（状态类内部使用）</summary>
    internal Task FireEventAsync(string eventName)
    {
        IStateMachine? machine = Machine;
        return machine is null ? Task.CompletedTask : machine.TriggerEventAsync(eventName);
    }

    #endregion

    #region IStationRuntime 实现（面向编排层/扫码/共享主页的通用面）

    /// <inheritdoc />
    public string ModuleId => ModuleIdValue;

    /// <inheritdoc />
    public object? ModuleProfileSection => Profile?.ModuleSection;

    /// <inheritdoc />
    public IStateMachine StateMachine => Machine!;

    /// <inheritdoc />
    public bool IsIdle
    {
        get
        {
            string state = Machine?.CurrentState ?? string.Empty;
            return state == HipotTestStates.Wait;
        }
    }

    /// <inheritdoc />
    public bool IsTesting
    {
        get
        {
            string state = Machine?.CurrentState ?? string.Empty;
            return state == HipotTestStates.Testing;
        }
    }

    /// <inheritdoc />
    public RuntimePhase GetPhase(string stateName) => stateName switch
    {
        HipotTestStates.Wait => RuntimePhase.Idle,
        HipotTestStates.ScanCheck => RuntimePhase.BarcodeCheck,
        HipotTestStates.Testing => RuntimePhase.RunForward,
        HipotTestStates.Completed => RuntimePhase.Completed,
        _ => RuntimePhase.Other
    };

    /// <inheritdoc />
    public Task StartFromIdleAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(HipotTestEvents.Start);

    /// <inheritdoc />
    /// <remarks>
    /// 阶段联动说明：ScanCheck 驻留轮询消费挂起条码，新码写入即覆盖旧码，无需触发；
    /// Wait 空闲直接发起校验；Testing（仪表正在执行 2-3 分钟测试）属锁窗，手动覆盖被拒；
    /// Completed 结果驻留期亦不接受新码（待清码回待机后再扫，避免结果被无提示顶掉）。
    /// </remarks>
    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        if (IsInLockWindow(state))
        {
            return Task.CompletedTask;
        }

        SetPendingBarcode(barcode);
        return state == HipotTestStates.Wait
            ? FireEventAsync(HipotTestEvents.Start)
            : Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 锁窗（Testing：仪表测试执行中）不清空不打断；Completed（结果驻留）清码即复位回待机；
    /// ScanCheck（校验等待窗口）清码回退待机；Wait 仅清理输入面。
    /// </remarks>
    public async Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        if (state == HipotTestStates.Testing)
        {
            return;
        }

        TakePendingBarcode();
        SerialNumber = null;

        if (state is HipotTestStates.ScanCheck or HipotTestStates.Completed)
        {
            await FireEventAsync(HipotTestEvents.Reset).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 当前状态是否处于锁窗（禁止设置/覆盖新序列号）：Testing（仪表测试执行中，不打断本轮）
    /// 与 Completed（结果驻留，待清码回待机）。
    /// </summary>
    private static bool IsInLockWindow(string state) =>
        state is HipotTestStates.Testing or HipotTestStates.Completed;

    /// <inheritdoc />
    public string StationCode => SerialNumber ?? string.Empty;

    /// <inheritdoc />
    public string CurrentStateDisplayName => LocalizeState(Machine?.CurrentState ?? string.Empty);

    /// <inheritdoc />
    public event EventHandler? ResultUpdated;

    /// <inheritdoc />
    public event EventHandler<StationErrorEventArgs>? ErrorReported;

    /// <inheritdoc />
    public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves() => [];

    /// <inheritdoc />
    public bool IsScanAwaitingState(string stateName) => stateName == HipotTestStates.ScanCheck;

    /// <inheritdoc />
    public Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        // 现场无 PLC：无法写扫码完成信号（ScanFlag），抢占广播降级为本地标记
        _preemptiveArmed = true;
        AppLogger.Info($"[{StationName}] 无 PLC 工位，抢占式扫码广播降级为本地标记", "HipotTest", category: LogCategory.Test);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        _preemptiveArmed = false;
        TakePendingBarcode();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source) => _preemptiveClaimSource = source;

    /// <summary>当前挂载的抢占领取来源（现场无 PLC 无消费路径；保留接口语义完整与单测断言）</summary>
    internal IPreemptiveClaimSource? PreemptiveClaimSource => _preemptiveClaimSource;

    /// <summary>抢占待领取标记（无 PLC 时仅本地标记；单测断言用）</summary>
    internal bool IsPreemptiveArmed => _preemptiveArmed;

    /// <summary>清抢占待领取标记（回待机即作废本轮广播，避免残留误判下一轮）</summary>
    internal void ResetPreemptiveFlags() => _preemptiveArmed = false;

    /// <inheritdoc />
    public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(HipotTestEvents.ScanInvalid);

    /// <inheritdoc />
    public Task OnStationStartedAsync(CancellationToken cancellationToken)
    {
        // 启动握手：现场无 PLC，仅探测并记录仪表可用性（测试启动时再次解析）
        IInstrumentDevice? instrument = ResolveInstrument();
        if (instrument is null)
        {
            AppLogger.Warn($"[{StationName}] 启动握手：注册表未发现 TH9110 仪器（测试启动时将再次解析）", "HipotTest", category: LogCategory.Test);
        }
        else
        {
            AppLogger.Info($"[{StationName}] 启动握手完成：仪器「{instrument.Name}」状态 {instrument.State}", "HipotTest", category: LogCategory.Test);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task PollIdleAsync(CancellationToken cancellationToken)
    {
        // 现场无 PLC 待机轮询源：待机期无周期性自处理，条码经 UI/扫码路由
        // 经 SubmitSerialNumberAsync 投递 Start 事件驱动（引擎支持驻留期事件即时消费）
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IPlcClient? PlcClient => null;

    /// <inheritdoc />
    public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
    {
        // 仪器测试参数由仪表侧设置（不进档案）：档案切换无参数可下发
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void RebindCollector(StationCollectorBinding binding)
    {
        // 绝缘耐压模块不使用采集器通道（Capabilities 声明无采集器），热重载重绑为空操作
    }

    /// <inheritdoc />
    public void RebindPlc(IPlcClient plc, int stationNumber)
    {
        // 现场无 PLC，热重载重绑为空操作
    }

    /// <summary>状态机状态名本地化（模块负责，共享主页仅消费 <see cref="CurrentStateDisplayName"/>）</summary>
    private static string LocalizeState(string state) => state switch
    {
        HipotTestStates.Wait => LanguageManager.Instance["STV_State_Wait"],
        HipotTestStates.ScanCheck => LanguageManager.Instance["STV_State_SequenceCheck"],
        HipotTestStates.Testing => LanguageManager.Instance["HIP_State_Testing"],
        HipotTestStates.Completed => LanguageManager.Instance["STV_State_Completed"],
        _ => state,
    };

    #endregion
}
