// ============================================================================
//  文件：TorqueTestContext.cs
//  说明：扭力测试工位上下文（每工位独立实例，数据隔离）。
//        职责：
//        - 持有工位信息、测试档案、当前结果与 PLC 地址表
//        - 经通道数据源订阅（ICollectorChannelSource，按工位绑定的有序通道列表
//          按帧消费：第 1 个通道=X 主轴、第 2 个=Y 力值；帧数据已为换算后物理值，
//          换算系数与清零值由数据采集框架在发布进事件总线前统一应用），
//          在帧回调中完成原点/角度突变过滤、传感器超量程保护、
//          扭矩上限检测与角度间隔分组收集（移植自旧 StateRunStatePositive 的数据路径）
//        - 组装 Go/Back/Total 曲线供数据处理引擎执行
// ============================================================================

using System.Collections.Concurrent;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.TorqueTest.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.TorqueTest;

/// <summary>
/// 扭力测试工位上下文。由 <see cref="TorqueTestStateMachineFactory.CreateStationContext"/> 按工位创建
/// （经编排层的每工位 DI 状态容器以 Scoped 服务激活，G7-7 选项②），
/// 各状态类通过构造函数共享同一实例（数据天然隔离于其他工位）。
/// 同时实现 <see cref="IStationRuntime"/>，供编排层/扫码路由/共享主页面向抽象消费。
/// </summary>
public sealed class TorqueTestContext : IStationRuntime, IHardwareAlarmProvider, IScanStepHost
{
    /// <summary>本上下文所属测试模块 ID（运行时抽象与档案分区的归属键）</summary>
    public const string ModuleIdValue = "TorqueTest";

    private readonly object _dataLock = new();

    // 去程/回程缓冲（X=角度，Y=扭矩）
    private readonly List<double> _goX = [];
    private readonly List<double> _goY = [];
    private readonly List<double> _backX = [];
    private readonly List<double> _backY = [];

    // 角度间隔分组状态（当前收集阶段有效）
    private double _groupStart;
    private double _groupSum;
    private int _groupCount;
    private double? _lastX;

    private volatile bool _collecting;        // 是否处于收集状态
    private volatile bool _collectingGoPhase; // true=去程收集 false=回程收集
    private volatile bool _emergencyRequested;
    private volatile bool _earlyReturnRequested;
    private volatile bool _earlyReturnNotified;

    private volatile bool _zeroCheckMonitoring; // 清零检查监视中（样本仅入监视缓冲，不进曲线）
    private readonly ConcurrentQueue<(double X, double Y)> _zeroCheckSamples = new();

    private IMultiChannelSubscription? _channelSubscription;
    private volatile BindingSnapshot? _binding;
    private volatile IPlcClient _plcClient;
    private PlcAccessGuard? _plcAccessGuard;
    private int _addressesStationNumber;

    /// <param name="stationNumber">工位号（从 1 开始）</param>
    /// <param name="stationName">工位名称（状态机名称）</param>
    /// <param name="profileName">测试档案名称</param>
    /// <param name="plcClient">该工位使用的 PLC 客户端</param>
    public TorqueTestContext(int stationNumber, string stationName, string profileName, IPlcClient plcClient)
    {
        ArgumentNullException.ThrowIfNull(plcClient);

        StationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName;
        _plcClient = plcClient;
        _addressesStationNumber = stationNumber;
    }

    #region 工位与档案信息

    /// <summary>工位号（从 1 开始）</summary>
    public int StationNumber { get; }

    /// <summary>工位名称（与状态机同名）</summary>
    public string StationName { get; }

    /// <summary>当前测试档案名称（工位页面可切换，完成状态按此重载档案）</summary>
    public string ProfileName { get; set; }

    /// <summary>当前测试档案（工厂创建时加载，完成状态刷新）</summary>
    public TestProfile? Profile { get; set; }

    /// <summary>
    /// 外部准入校验（组合根注入；null = 未接入集成层，序列号校验只走本地档案规则）。
    /// 端点选择由本模块描述符的绑定声明决定（Mes 过漏站 TestPermit193），由工厂在创建上下文时写入。
    /// </summary>
    public IScanExternalValidation? ExternalValidation { get; init; }

    /// <summary>重测限制闸口（组合根注入；null = 未接入，扫码校验不做重测限制判定）。</summary>
    public IRetestLimitGate? RetestLimitGate { get; init; }

    /// <summary>本次测试的数据链图执行结果（完成状态写入）；写入时触发 <see cref="ResultUpdated"/></summary>
    public GraphExecutionResult? CurrentResult
    {
        get => _currentResult;
        set
        {
            _currentResult = value;
            ResultUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private GraphExecutionResult? _currentResult;

    /// <summary>本次测试开始时间（清零检查状态进入时刻；测试完成后据此计算时长）</summary>
    public DateTime? TestStartedAt { get; set; }

    /// <summary>本次测试完成时间（完成状态执行数据链前记录；持久化保存按其落库与分目录）</summary>
    public DateTime? TestFinishedAt { get; set; }

    /// <summary>错误信息（急停等异常状态记录）。非空写入即上报 <see cref="ErrorReported"/>
    /// （供组合根桥接居中弹窗，凡产生 ErrorMessage 即弹）；设 null（各状态复位）不触发。</summary>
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

    /// <summary>该工位使用的 PLC 客户端（已装地址权限表时为 <see cref="PlcAccessGuard"/> 包装实例；
    /// PLC 配置热重载时经 <see cref="UpdatePlcClient"/> 更换）</summary>
    public IPlcClient PlcClient => _plcClient;

    /// <summary>更新工位 PLC 客户端（热重载即时生效；状态机各状态均经本属性访问）。
    /// 已声明地址权限表时自动重新包一层读写网关（沿用当前生效表）。</summary>
    public void UpdatePlcClient(IPlcClient plcClient)
    {
        ArgumentNullException.ThrowIfNull(plcClient);
        if (_plcAccessGuard is { AddressTable: { } table })
        {
            // 直接采用新客户端包层（编排层传入的是 IPlcManager 裸实例，不会套套层）
            _plcAccessGuard = new PlcAccessGuard(plcClient, table);
            _plcClient = _plcAccessGuard;
        }
        else
        {
            _plcClient = plcClient;
        }
    }

    /// <summary>
    /// 模块侧声明的 PLC 地址权限表（可空：不声明 = 不经网关、读写直通，旧行为等价）。
    /// 赋值即安装/原子替换 <see cref="PlcAccessGuard"/> 快照；权限为代码内固定属性，不进档案。
    /// </summary>
    public IPlcAddressTable? AddressTable
    {
        get => _plcAccessGuard?.AddressTable;
        set
        {
            if (value is null)
            {
                return;
            }

            // 以当前底层真实客户端重建网关（避免 Guard 套 Guard）
            IPlcClient inner = _plcAccessGuard ?? _plcClient;
            _plcAccessGuard = new PlcAccessGuard(inner, value);
            _plcClient = _plcAccessGuard;
        }
    }

    /// <summary>PLC 地址表（默认按工位偏移规则生成，可覆盖）</summary>
    public TorqueTestPlcAddresses Addresses { get; set; } = new();

    #endregion

    #region 档案参数下发

    /// <summary>
    /// 向 PLC 下发当前档案的测试运行参数，对应旧程序 LoadArchiveParams：PLC 据此驱动机构动作。
    /// 换算口径与旧程序一致：启始/终止角度按档案原值下发（不乘减速比），四路速度乘电机减速比换算到电机侧；
    /// 浮点寄存器一律先转 float（与旧程序 (float) 强转一致，避免写成 double 多占寄存器）。
    /// 减速比分母为 0 时按 1 处理。Profile 为空（无档案工位）时跳过。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task PushRunParametersToPlcAsync(CancellationToken cancellationToken = default)
    {
        TestProfile? profile = Profile;
        if (profile is null)
        {
            return;
        }

        if (profile.ModuleSection is not TorqueTestProfileSection run)
        {
            return;
        }
        double reductionRatio = run.ReductionRatioDenominator == 0
            ? 1
            : (double)run.ReductionRatioNumerator / run.ReductionRatioDenominator;

        await PlcClient.WriteAsync<int>(Addresses.SpaceTimesAddr, run.SpaceTimes, cancellationToken).ConfigureAwait(false);
        await PlcClient.WriteAsync<float>(Addresses.TestBackPauseTimeAddr, (float)run.BackPauseTime, cancellationToken).ConfigureAwait(false);
        await PlcClient.WriteAsync<float>(Addresses.TestWaitTimeAddr, (float)run.WaitTime, cancellationToken).ConfigureAwait(false);
        // 角度不乘减速比：旧程序即按档案原值写 PLC，机械角度与电机侧换算由 PLC 负责
        await PlcClient.WriteAsync<float>(Addresses.TestStartPositionAddr, (float)run.AngleLow, cancellationToken).ConfigureAwait(false);
        await PlcClient.WriteAsync<float>(Addresses.TestEndPositionAddr, (float)run.AngleHigh, cancellationToken).ConfigureAwait(false);
        await PlcClient.WriteAsync<float>(Addresses.TestGoSpeedAddr, (float)(run.SpeedPos * reductionRatio), cancellationToken).ConfigureAwait(false);
        await PlcClient.WriteAsync<float>(Addresses.TestReturnSpeedAddr, (float)(run.SpeedNeg * reductionRatio), cancellationToken).ConfigureAwait(false);
        await PlcClient.WriteAsync<float>(Addresses.TestSpaceGoSpeedAddr, (float)(run.SpaceSpeedPos * reductionRatio), cancellationToken).ConfigureAwait(false);
        await PlcClient.WriteAsync<float>(Addresses.TestSpaceReturnSpeedAddr, (float)(run.SpaceSpeedNeg * reductionRatio), cancellationToken).ConfigureAwait(false);
    }

    #endregion

    #region 序列号校验

    private string? _pendingBarcode;

    private string? _serialNumber;

    // 抢占式扫码（多工位共用一枪）：已广播待领取、本轮启动来自抢占领取
    private volatile bool _preemptiveArmed;
    private volatile bool _startFromPreemptive;

    // 抢占领取来源（由扫码路由经 AttachPreemptiveClaimSource 注入；G6-10/A3b 取代原公开可写委托字段）
    private IPreemptiveClaimSource? _preemptiveClaimSource;

    /// <inheritdoc />
    public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source) => _preemptiveClaimSource = source;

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
    /// 写入发生在序列号校验状态的后台轮询里，订阅方需自行切回 UI 线程（实现 <see cref="IStationRuntime.SerialNumberChanged"/>）。
    /// </summary>
    public event EventHandler? SerialNumberChanged;

    /// <summary>
    /// 扫码等待超时(ms)；0 = 不限时（默认）。
    /// 开自动扫码时由扫码路由对齐为枪侧触发超时（两者共用一个时间），未开则保持默认值。
    /// </summary>
    public int ScanTimeoutMs { get; set; } = 0;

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
            Profile?.CodeRule,
            Profile?.CodeRuleRegularExpressionEnable ?? true,
            StationName,
            ModuleIdValue)
            ? null
            : ScanCodeValidationService.FormatProfileRuleFailure(StationNumber, barcode);

    string IScanStepHost.FormatScanTimeoutMessage()
        => ScanCodeValidationService.FormatScanTimeout(StationNumber, ScanTimeoutMs);

    async Task<ScanStepOutcome> IScanStepHost.OnScanVerifiedAsync(string barcode, CancellationToken cancellationToken)
    {
        SerialNumber = barcode;
        await TryWriteScanFlagAsync(1, cancellationToken).ConfigureAwait(false);

        // 入口闸门：清零检查只能由 PLC 发送 11 采集标志驱动进入，上位机不得自行推进；
        // 校验通过后在此留守，被事件打断则不触发任何转换
        (bool plcStarted, string? rescan) = await WaitForPlcStartFlagAsync(cancellationToken)
            .ConfigureAwait(false);
        if (plcStarted)
        {
            await FireEventAsync(TorqueTestEvents.BarcodeVerified).ConfigureAwait(false);
            return ScanStepOutcome.Completed;
        }

        // 等 11 期间来了新码：交回扫码循环按新码重校验并覆盖序列号，本轮不转换
        if (rescan is not null)
        {
            SetPendingBarcode(rescan);
            return ScanStepOutcome.Retry;
        }

        // 被清空/重置等转换事件打断
        return ScanStepOutcome.Aborted;
    }

    async Task IScanStepHost.OnScanRejectedAsync(string reason, ScanRejectKind? kind, bool isTimeout, CancellationToken cancellationToken)
    {
        ErrorMessage = reason;

        // 超时与旧实现一致：不写 PLC，直接回等待
        if (!isTimeout)
        {
            await WriteValidationFailureFlagAsync(cancellationToken).ConfigureAwait(false);
        }

        await FireEventAsync(TorqueTestEvents.BarcodeInvalid).ConfigureAwait(false);
    }

    /// <summary>
    /// 校验失败回写：抢占领取启动的本轮写采集标志 CollectFlag=5（令 PLC 停止流程，且因回退 Wait 不进清零检查故不会写 TestEndFlag=1）；
    /// 非抢占失败维持旧语义写扫码标志 ScanFlag=5。
    /// </summary>
    private async Task WriteValidationFailureFlagAsync(CancellationToken cancellationToken)
    {
        if (IsStartFromPreemptive)
        {
            try
            {
                await PlcClient.WriteAsync<ushort>(Addresses.CollectFlagAddr, 5, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // PLC 离线/写失败降级：失败结论已定，不阻断回退待机
            }
            return;
        }

        await TryWriteScanFlagAsync(5, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 留守等 PLC 采集标志 11（进清零检查的唯一入口条件，旧程序由 PLC 发起而非上位机推进）：
    /// <list type="bullet">
    /// <item>11 → PlcStarted=true，允许触发 <see cref="TorqueTestEvents.BarcodeVerified"/> 进清零检查</item>
    /// <item>1 → PLC 已跳过清零窗口直接发起去程（对应旧 StateStop 的 1→去程），同样放行，
    /// 由清零检查状态首轮读到 1 立即转去程</item>
    /// <item>0 等其它值 → 机器尚未发起，继续留守；PLC 离线/读失败静默重试，不计时不报错</item>
    /// <item>留守期间到达的新条码 → 原样返回给扫码循环重新校验（“校验期新码覆盖旧码”）</item>
    /// </list>
    /// 无超时保护（旧程序语义：机器未发起则一直等），仅由转换事件取消驻留任务而退出。
    /// </summary>
    /// <param name="cancellationToken">取消令牌（事件到达时由引擎取消驻留）</param>
    /// <returns>PlcStarted = PLC 已发起本周期，可进清零检查；RescanBarcode = 需重新校验的新条码；
    /// 两者均空/false = 被取消打断，不触发转换</returns>
    private async Task<(bool PlcStarted, string? RescanBarcode)> WaitForPlcStartFlagAsync(CancellationToken cancellationToken)
    {
        AppLogger.Debug($"[{StationName}] 序列号校验通过，等待 PLC 采集标志(11) 发起清零检查", "TorqueTest", category: LogCategory.Test);
        bool readFailuresLogged = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            // 新码优先：先取挂起条码再读寄存器，保证 PLC 离线时重扫码也能被即时接手
            string? rescan = TakePendingBarcode();
            if (!string.IsNullOrWhiteSpace(rescan))
            {
                return (false, rescan);
            }

            ushort collectFlag;
            try
            {
                collectFlag = await PlcClient
                    .ReadAsync<ushort>(Addresses.CollectFlagAddr, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PlcNotConnectedException)
            {
                // 离线静默重试：链路恢复后继续判定，不阻断校验结论与状态流转
                await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (InvalidOperationException ex)
            {
                // 连接后的读失败：只记一次避免刷日志（仍留守等 11，无超时保护）
                if (!readFailuresLogged)
                {
                    readFailuresLogged = true;
                    AppLogger.Warn($"[{StationName}] 等 11 期间采集标志读取失败，继续重试：{ex.Message}", "TorqueTest", category: LogCategory.Test);
                }

                await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (collectFlag == 11 || collectFlag == 1)
            {
                AppLogger.Debug($"[{StationName}] 收到 PLC 采集标志 {collectFlag}，进入清零检查", "TorqueTest", category: LogCategory.Test);
                return (true, null);
            }

            await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        // 被转换事件打断（清空/重置/重设序列号等）：不触发 BarcodeVerified
        return (false, null);
    }

    #endregion

    #region 采集保护参数

    /// <summary>
    /// 传感器扭矩量程保护值；|Y| 达到该值时触发急停保护。
    /// 默认 double.PositiveInfinity（不保护），现场按传感器量程设置。
    /// </summary>
    public double SensorTorqueRange { get; set; } = double.PositiveInfinity;

    /// <summary>传感器超量程保护已触发（轮询状态读取后转急停事件）</summary>
    public bool EmergencyRequested => _emergencyRequested;

    /// <summary>扭矩达到提前回程阈值（轮询状态读取后写 PLC 反向标志）</summary>
    public bool EarlyReturnRequested => _earlyReturnRequested;

    /// <summary>
    /// 重置保护请求标志（新一轮测试周期进入清零检查时调用）：
    /// 清空上轮遗留的急停/提前回程请求，避免异常复位后新周期被旧标志立即打断。
    /// </summary>
    public void ResetProtectionState()
    {
        _emergencyRequested = false;
        _earlyReturnRequested = false;
        _earlyReturnNotified = false;
    }

    /// <summary>单阶段（去程/回程）轮询超时上限(ms)，超时转急停</summary>
    public int RunTimeoutMs { get; set; } = 600_000;

    /// <summary>PLC 采集标志轮询间隔(ms)</summary>
    public int PollIntervalMs { get; set; } = 100;

    /// <summary>PLC 连续读取失败上限（达到后转急停）</summary>
    public int MaxConsecutiveReadFailures { get; set; } = 5;

    #endregion

    #region 清零检查监视

    /// <summary>
    /// 开始清零检查监视：清空监视缓冲并开启样本入队。
    /// 监视期间样本只记录原始 X/Y（供清零检查状态消费），不进入去程/回程曲线缓冲，
    /// 对应旧程序 StateStartZeroCheck 直接消费采集队列的数据路径。
    /// </summary>
    public void StartZeroCheckMonitoring()
    {
        // 只清除旧数据，新数据由 OnDataFrame 入队（对应旧程序 Enter 清队列语义）
        while (_zeroCheckSamples.TryDequeue(out _))
        {
        }
        _zeroCheckMonitoring = true;
    }

    /// <summary>停止清零检查监视（缓冲保留，状态退出后可继续取数）</summary>
    public void StopZeroCheckMonitoring()
    {
        _zeroCheckMonitoring = false;
    }

    /// <summary>取出一条清零检查监视样本（无样本返回 false）</summary>
    public bool TryDequeueZeroCheckSample(out double x, out double y)
    {
        if (_zeroCheckSamples.TryDequeue(out (double X, double Y) sample))
        {
            x = sample.X;
            y = sample.Y;
            return true;
        }
        x = 0;
        y = 0;
        return false;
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

    #region 数据收集

    /// <summary>开始去程收集：清空 Go/Back 缓冲并重置分组状态</summary>
    public void StartGoCollection()
    {
        lock (_dataLock)
        {
            _goX.Clear();
            _goY.Clear();
            _backX.Clear();
            _backY.Clear();
            ResetGroupState();
            _collectingGoPhase = true;
            _collecting = true;
            _emergencyRequested = false;
            _earlyReturnRequested = false;
            _earlyReturnNotified = false;
        }
    }

    /// <summary>开始回程收集：清空 Back 缓冲并重置分组状态</summary>
    public void StartBackCollection()
    {
        lock (_dataLock)
        {
            _backX.Clear();
            _backY.Clear();
            ResetGroupState();
            _collectingGoPhase = false;
            _collecting = true;
        }
    }

    /// <summary>
    /// 停止收集：提交当前角度分组末组，后续数据忽略。
    /// 由完成/急停/停止状态调用。
    /// </summary>
    public void StopCollection()
    {
        lock (_dataLock)
        {
            FlushGroup();
            _collecting = false;
        }
    }

    private void ResetGroupState()
    {
        _groupStart = 0;
        _groupSum = 0;
        _groupCount = 0;
        _lastX = null;
    }

    /// <summary>
    /// 去程曲线线程安全快照（UI 定时拉取渲染，与数据处理引擎输入一致）。
    /// 含未提交的当前角度分组均值。
    /// </summary>
    public (double[] Xs, double[] Ys) GetGoSnapshot()
    {
        lock (_dataLock)
        {
            // 当前未提交分组的均值先行提交到快照（不改动缓冲本体）
            int baseCount = _goX.Count;
            double pendingX = 0, pendingY = 0;
            bool hasPending = false;
            if (_collecting && _collectingGoPhase && _groupCount >= 1)
            {
                pendingX = _groupStart;
                pendingY = _groupSum / _groupCount;
                hasPending = true;
            }

            double[] xs = new double[baseCount + (hasPending ? 1 : 0)];
            double[] ys = new double[xs.Length];
            _goX.CopyTo(xs);
            _goY.CopyTo(ys);
            if (hasPending)
            {
                xs[baseCount] = pendingX;
                ys[baseCount] = pendingY;
            }
            return (xs, ys);
        }
    }

    /// <summary>
    /// 回程曲线线程安全快照（UI 定时拉取渲染）。
    /// 含未提交的当前角度分组均值。
    /// </summary>
    public (double[] Xs, double[] Ys) GetBackSnapshot()
    {
        lock (_dataLock)
        {
            int baseCount = _backX.Count;
            double pendingX = 0, pendingY = 0;
            bool hasPending = false;
            if (_collecting && !_collectingGoPhase && _groupCount >= 1)
            {
                pendingX = _groupStart;
                pendingY = _groupSum / _groupCount;
                hasPending = true;
            }

            double[] xs = new double[baseCount + (hasPending ? 1 : 0)];
            double[] ys = new double[xs.Length];
            _backX.CopyTo(xs);
            _backY.CopyTo(ys);
            if (hasPending)
            {
                xs[baseCount] = pendingX;
                ys[baseCount] = pendingY;
            }
            return (xs, ys);
        }
    }

    /// <summary>提交当前角度分组的均值（至少 1 个点才产出）</summary>
    private void FlushGroup()
    {
        if (_groupCount >= 1)
        {
            List<double> xs = _collectingGoPhase ? _goX : _backX;
            List<double> ys = _collectingGoPhase ? _goY : _backY;
            xs.Add(_groupStart);
            ys.Add(_groupSum / _groupCount);
        }
        _groupCount = 0;
        _groupSum = 0;
    }

    /// <summary>
    /// 确保已通过通道数据源订阅采样（幂等）。由工厂在创建工位时调用，
    /// 数据源按工位绑定的采集器名称与有序通道列表按帧交付数据。
    /// 绑定通道不足 2 个（无主轴/力值对）时不订阅。
    /// </summary>
    internal void EnsureSubscribed(ICollectorChannelSource source, StationCollectorBinding binding)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(binding);
        if (_channelSubscription != null)
        {
            return;
        }

        if (binding.Channels.Count < 2)
        {
            AppLogger.Warn($"工位 {StationName} 绑定的数据通道不足 2 个，跳过通道数据订阅", "TorqueTest", category: LogCategory.Config);
            return;
        }

        _binding = new BindingSnapshot(binding.CollectorName, binding.Channels.ToArray());
        _channelSubscription = source.Subscribe(binding.CollectorName, binding.Channels, OnChannelFrame);
    }

    /// <summary>
    /// 更新通道绑定（实时重绑，保存硬件设置后由编排服务调用；同采集器类型内即时生效），
    /// 同时刷新绑定暴露（调试页据此构建通道行）。
    /// </summary>
    /// <param name="collectorName">采集器名称</param>
    /// <param name="channels">有序通道 Id 列表</param>
    public void UpdateChannelBinding(string collectorName, IReadOnlyList<string> channels)
    {
        // volatile 字段直接赋值即具原子与可见性语义（勿用 Volatile.Write 传递 ref，会触发 CS0420）
        _binding = new BindingSnapshot(collectorName, channels.ToArray());
        _channelSubscription?.Update(collectorName, channels);
    }

    /// <summary>当前绑定的采集器名称（未绑定时为 null；调试页构建通道行用）</summary>
    public string? BoundCollectorName => _binding?.CollectorName;

    /// <summary>当前绑定的有序通道 Id 列表（未绑定时为空；调试页构建通道行用）</summary>
    public IReadOnlyList<string> BoundChannels => _binding?.Channels ?? [];

    /// <summary>取消通道数据源订阅</summary>
    public void Unsubscribe()
    {
        _channelSubscription?.Dispose();
        _channelSubscription = null;
    }

    /// <summary>
    /// 通道帧回调：帧内逐采样点换算 → 原点/突变过滤 → 传感器保护/扭矩上限检测
    /// → 角度间隔分组收集（等价移植旧 StateRunStatePositive.ProcessBatchData 路径）。
    /// 在通道数据源分发线程执行，仅做轻量计算。
    /// </summary>
    internal void OnChannelFrame(ChannelFrame frame)
    {
        // 收集（去程/回程）或清零检查监视任一开启时才处理
        bool collecting = _collecting;
        bool monitoring = _zeroCheckMonitoring;
        if (!collecting && !monitoring)
        {
            return;
        }

        // 采集参数快照（档案可在测试间隙被编辑，读时取最新；无段时取档案段默认档）
        TorqueTestProfileSection? run = RunSettings;
        double degInterval = run?.DegInterval ?? 0.1;
        bool ignoreOrigin = run?.IsIgnoreOrigin ?? true;
        bool ignoreMutation = run?.IsIgnoreMutationAngle ?? false;
        double mutationInterval = run?.AngleMutationInterval ?? 0.2;

        // 提前回程阈值：上限扭矩 × 上限百分比（对应旧 CheckTorque 逻辑）
        bool torqueCheckEnabled = run is not null && run.TorqueChecked;
        double earlyReturnThreshold = run is null
            ? double.PositiveInfinity
            : run.TorqueLimitHigh * run.TorqueLimitPercentHigh;

        lock (_dataLock)
        {
            // 帧内逐采样点处理：同一采样点的各通道值同源配对
            // （第 1 个通道=X 主轴、第 2 个=Y 力值）
            foreach (double[] values in frame.Samples)
            {
                if (values.Length < 2)
                {
                    continue;
                }

                // 帧数据已为换算后物理值（原始值 × 换算系数 + 清零值，框架在发布前统一应用）
                double x = values[0];
                double y = values[1];

                // 清零检查监视：样本直接入监视缓冲（不做原点/突变过滤，
                // 对应旧程序清零检查直接消费采集队列），仅做传感器保护
                if (monitoring)
                {
                    if (CheckSensorRange(y))
                    {
                        continue;
                    }
                    _zeroCheckSamples.Enqueue((x, y));
                    if (!collecting)
                    {
                        continue;
                    }
                }

                // 忽略原点数据（X=0 且 Y=0）
                if (ignoreOrigin && x == 0 && y == 0)
                {
                    continue;
                }

                // 忽略角度突变数据
                if (ignoreMutation && _lastX.HasValue && Math.Abs(x - _lastX.Value) > mutationInterval)
                {
                    _lastX = x;
                    continue;
                }

                // 传感器超量程保护（损坏风险）
                if (CheckSensorRange(y))
                {
                    continue;
                }

                // 扭矩上限检测（提前回程，由轮询状态写 PLC 反向标志）
                if (torqueCheckEnabled && y >= earlyReturnThreshold)
                {
                    _earlyReturnRequested = true;
                }

                List<double> xs = _collectingGoPhase ? _goX : _backX;
                List<double> ys = _collectingGoPhase ? _goY : _backY;

                if (degInterval > 0)
                {
                    // 角度间隔分组：按 Round(x/interval)*interval 归组，组内取均值
                    double normalizedX = Math.Round(x / degInterval) * degInterval;
                    if (_groupCount == 0)
                    {
                        _groupStart = normalizedX;
                        _groupSum = y;
                        _groupCount = 1;
                    }
                    else if (Math.Abs(normalizedX - _groupStart) < 1e-9)
                    {
                        _groupSum += y;
                        _groupCount++;
                    }
                    else
                    {
                        FlushGroup();
                        _groupStart = normalizedX;
                        _groupSum = y;
                        _groupCount = 1;
                    }
                }
                else
                {
                    // 不分组：逐点保留
                    xs.Add(x);
                    ys.Add(y);
                }

                _lastX = x;
            }
        }
    }

    /// <summary>
    /// 传感器超量程保护检查：|y| 达到量程时置位急停请求并记录错误信息。
    /// </summary>
    /// <param name="y">换算后的扭矩值</param>
    /// <returns>true=已超量程（调用方应立即停止处理并返回）</returns>
    private bool CheckSensorRange(double y)
    {
        if (Math.Abs(y) < SensorTorqueRange)
        {
            return false;
        }

        _emergencyRequested = true;
        ErrorMessage = string.Format(LanguageManager.Instance["LOG_TorqueOverRange"], y, SensorTorqueRange);
        return true;
    }

    /// <summary>已通知 PLC 提前回程（避免重复写标志，轮询状态内部使用）</summary>
    internal bool TryMarkEarlyReturnNotified()
    {
        if (_earlyReturnNotified)
        {
            return false;
        }
        _earlyReturnNotified = true;
        return true;
    }

    #endregion

    #region 曲线组装

    /// <summary>去程数据点数量（不含未提交的分组）</summary>
    public int GoPointCount { get { lock (_dataLock) return _goX.Count; } }

    /// <summary>回程数据点数量（不含未提交的分组）</summary>
    public int BackPointCount { get { lock (_dataLock) return _backX.Count; } }

    /// <summary>组装去程曲线（提交末组后快照）</summary>
    public CurveData BuildGoCurve()
    {
        lock (_dataLock)
        {
            FlushGroup();
            return new CurveData([.. _goX], [.. _goY]);
        }
    }

    /// <summary>组装回程曲线（提交末组后快照）</summary>
    public CurveData BuildBackCurve()
    {
        lock (_dataLock)
        {
            FlushGroup();
            return new CurveData([.. _backX], [.. _backY]);
        }
    }

    /// <summary>组装全程曲线（去程 + 回程顺序拼接）</summary>
    public CurveData BuildTotalCurve()
    {
        lock (_dataLock)
        {
            FlushGroup();
            int total = _goX.Count + _backX.Count;
            double[] x = new double[total];
            double[] y = new double[total];
            _goX.CopyTo(x, 0);
            _goY.CopyTo(y, 0);
            _backX.CopyTo(x, _goX.Count);
            _backY.CopyTo(y, _goY.Count);
            return new CurveData(x, y);
        }
    }

    #endregion

    #region IStationRuntime 实现（面向编排层/扫码/共享主页的通用面）

    /// <inheritdoc />
    public string ModuleId => ModuleIdValue;

    /// <inheritdoc />
    public object? ModuleProfileSection => Profile?.ModuleSection;

    /// <summary>当前档案的扭力测试段（迁自原 TestRunSettings）；无段/未注册时为 null</summary>
    public TorqueTestProfileSection? RunSettings => Profile?.ModuleSection as TorqueTestProfileSection;

    /// <inheritdoc />
    public IStateMachine StateMachine => Machine!;

    /// <inheritdoc />
    public bool IsIdle
    {
        get
        {
            string state = Machine?.CurrentState ?? string.Empty;
            return state == TorqueTestStates.Wait;
        }
    }

    /// <inheritdoc />
    public bool IsTesting
    {
        get
        {
            string state = Machine?.CurrentState ?? string.Empty;
            return state is TorqueTestStates.StartZeroCheck
                or TorqueTestStates.RunPositive
                or TorqueTestStates.RunNegative;
        }
    }

    /// <inheritdoc />
    public RuntimePhase GetPhase(string stateName) => stateName switch
    {
        TorqueTestStates.Wait => RuntimePhase.Idle,
        TorqueTestStates.SequenceCheck => RuntimePhase.BarcodeCheck,
        TorqueTestStates.RunPositive => RuntimePhase.RunForward,
        TorqueTestStates.Completed => RuntimePhase.Completed,
        _ => RuntimePhase.Other
    };

    /// <inheritdoc />
    public Task StartFromIdleAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(TorqueTestEvents.Start);

    /// <inheritdoc />
    /// <remarks>
    /// 阶段联动说明：SequenceCheck 驻留轮询消费挂起条码，新码写入即覆盖旧码，无需触发；
    /// Wait 空闲直接发起校验；去程/回程/完成与清零检查（StartZeroCheck：机构已由 PLC 从零位
    /// 驱动到启始位，虽不采集数据但必须先绑定序列号防错绑）均属锁窗，手动覆盖被拒。
    /// 注：校验通过后的流程推进由 PLC 接管——SequenceCheck 会留守等采集标志 11 才进清零检查，
    /// 因此上位机发起的 Start 仅能停在校验阶段，不会把机构带进清零检查。
    /// </remarks>
    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        // 锁窗（机构已动，含清零检查/去/回/完成）：手动设置序列号被拒，不改挂起、不触发
        if (IsInLockWindow(state))
        {
            return Task.CompletedTask;
        }

        SetPendingBarcode(barcode);
        return state switch
        {
            TorqueTestStates.Wait => FireEventAsync(TorqueTestEvents.Start),
            _ => Task.CompletedTask,
        };
    }

    /// <inheritdoc />
    public async Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        // 锁窗（清零检查/去/回/完成，机构已动）：不清空序列号、不动挂起/ScanFlag、不回退，保住本轮已绑定序列号
        if (IsInLockWindow(state))
        {
            return;
        }

        // 丢弃挂起条码并清除已校验序列号（赋值 null 触发 SerialNumberChanged，主页同步刷新）
        TakePendingBarcode();
        SerialNumber = null;

        // 清扫码完成信号（ScanFlag=0）：未屏蔽扫码时 PLC 据此不再响应按钮发起采集信号
        await TryWriteScanFlagAsync(0, cancellationToken).ConfigureAwait(false);

        // 仅在机构未动的校验等待窗口回退待机（清零检查/去/回/完成已前置拦截）；待机态无需回退
        if (state == TorqueTestStates.SequenceCheck)
        {
            await FireEventAsync(TorqueTestEvents.Reset).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 当前状态是否处于锁窗（禁止清空/覆盖序列号）：清零检查（机构已由 PLC 从零位驱动到启始位、
    /// 虽不采集数据但须保持已绑定序列号防错绑）/去程/回程/完成——机构已动作或收尾。
    /// </summary>
    private static bool IsInLockWindow(string state) =>
        state is TorqueTestStates.StartZeroCheck
            or TorqueTestStates.RunPositive
            or TorqueTestStates.RunNegative
            or TorqueTestStates.Completed;

    /// <summary>尽力写 PLC 扫码完成标志（1=有码可启动/0=清码），PLC 离线/写失败降级忽略（不阻断清空/广播）</summary>
    /// <param name="value">标志值</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task TryWriteScanFlagAsync(ushort value, CancellationToken cancellationToken)
    {
        try
        {
            await PlcClient.WriteAsync<ushort>(Addresses.ScanFlagAddr, value, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // PLC 离线/写失败降级：调用点均Best-effort，不影响本地状态流转
        }
    }

    /// <inheritdoc />
    public string StationCode => SerialNumber ?? string.Empty;

    /// <inheritdoc />
    public string CurrentStateDisplayName => LocalizeState(Machine?.CurrentState ?? string.Empty);

    /// <inheritdoc />
    public event EventHandler? ResultUpdated;

    /// <inheritdoc />
    public event EventHandler<StationErrorEventArgs>? ErrorReported;

    /// <inheritdoc />
    public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves()
    {
        (double[] goX, double[] goY) = GetGoSnapshot();
        (double[] backX, double[] backY) = GetBackSnapshot();
        List<LiveCurveSnapshot> curves = [];
        if (goX.Length > 0)
        {
            curves.Add(new LiveCurveSnapshot("Go", "#F5222D", "STV_GoCurve", goX, goY));
        }
        if (backX.Length > 0)
        {
            curves.Add(new LiveCurveSnapshot("Back", "#1677FF", "STV_BackCurve", backX, backY));
        }
        return curves;
    }

    /// <inheritdoc />
    public bool IsScanAwaitingState(string stateName) => stateName == TorqueTestStates.SequenceCheck;

    /// <summary>本轮序列号校验是否源自抢占领取（决定校验失败时回写采集标志=5 而非扫码标志=5）。</summary>
    public bool IsStartFromPreemptive => _startFromPreemptive;

    /// <inheritdoc />
    public async Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        // 广播“扫码完成”：置抢占待领取态并写 ScanFlag=1（PLC 据此才肯发采集信号）；实际码领取时从共享池取最新
        _preemptiveArmed = true;
        await TryWriteScanFlagAsync(1, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        // 同枪其余空闲工位被清：失效待领取态并写 ScanFlag=0
        _preemptiveArmed = false;
        TakePendingBarcode();
        await TryWriteScanFlagAsync(0, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void ResetPreemptiveFlags()
    {
        // Wait 进入时清残留（异常复位/未领取遗留），避免影响下一轮
        _preemptiveArmed = false;
        _startFromPreemptive = false;
    }

    /// <inheritdoc />
    public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(TorqueTestEvents.BarcodeInvalid);

    /// <inheritdoc />
    public async Task OnStationStartedAsync(CancellationToken cancellationToken)
    {
        // 启动握手（对应旧程序 InitPLC + LoadArchiveParams）：PLC 未连接跳过降级
        IPlcClient plc = _plcClient;
        if (!plc.IsConnected)
        {
            AppLogger.Info($"工位 {StationName} 启动握手跳过（PLC {plc.Name} 未连接）", "Station", category: LogCategory.Test);
            return;
        }

        await plc.WriteAsync<ushort>(Addresses.AutoSwitchAddr, 1, cancellationToken).ConfigureAwait(false);
        await plc.WriteAsync<ushort>(Addresses.CollectFlagAddr, 6, cancellationToken).ConfigureAwait(false);

        if (Profile is not null)
        {
            await PushRunParametersToPlcAsync(cancellationToken).ConfigureAwait(false);
            AppLogger.Info($"工位 {StationName} 启动握手完成（档案 {ProfileName} 运行参数已下发）", "Station", category: LogCategory.Test);
        }
        else
        {
            AppLogger.Info($"工位 {StationName} 启动握手完成（无档案，参数沿用上次）", "Station", category: LogCategory.Test);
        }
    }

    /// <inheritdoc />
    public async Task PollIdleAsync(CancellationToken cancellationToken)
    {
        // 仅待机（Wait）态轮询 PLC 采集标志并投递事件（对应旧 StateStop 待机轮询：11→Start、1→PlcGoStarted）
        if ((Machine?.CurrentState ?? string.Empty) != TorqueTestStates.Wait)
        {
            return;
        }

        ushort collectFlag = await _plcClient
            .ReadAsync<ushort>(Addresses.CollectFlagAddr, cancellationToken)
            .ConfigureAwait(false);

        if (collectFlag == 11)
        {
            // 抢占领取：本工位是首个收到启动信号(11)的已广播工位→从共享池取最新码后发起校验
            if (_preemptiveArmed)
            {
                _preemptiveArmed = false;
                _startFromPreemptive = true;
                string? claimed = _preemptiveClaimSource is null ? null : await _preemptiveClaimSource.ClaimAsync().ConfigureAwait(false);
                if (!string.IsNullOrEmpty(claimed))
                {
                    SetPendingBarcode(claimed!);
                }
                AppLogger.Debug($"工位 {StationName} 抢占领取启动信号(11)，发起序列号校验", "Station", category: LogCategory.Test);
                await FireEventAsync(TorqueTestEvents.Start).ConfigureAwait(false);
                return;
            }

            AppLogger.Debug($"工位 {StationName} 待机检测到 PLC 请求开始(11)，发起序列号校验流程", "Station", category: LogCategory.Test);
            await FireEventAsync(TorqueTestEvents.Start).ConfigureAwait(false);
        }
        else if (collectFlag == 1)
        {
            // 抢占领取（PLC 直接去程）：取最新码写入序列号（机构已动不再本地校验，仅落库保留），并清其余
            if (_preemptiveArmed)
            {
                _preemptiveArmed = false;
                _startFromPreemptive = true;
                string? claimed = _preemptiveClaimSource is null ? null : await _preemptiveClaimSource.ClaimAsync().ConfigureAwait(false);
                if (!string.IsNullOrEmpty(claimed))
                {
                    SerialNumber = claimed;
                }
            }

            AppLogger.Debug($"工位 {StationName} 待机检测到 PLC 已去程(1)，直接进入去程状态", "Station", category: LogCategory.Test);
            await FireEventAsync(TorqueTestEvents.PlcGoStarted).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void RebindCollector(StationCollectorBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        UpdateChannelBinding(binding.CollectorName, binding.Channels);
    }

    /// <inheritdoc />
    public void RebindPlc(IPlcClient plc, int stationNumber)
    {
        if (_addressesStationNumber != stationNumber)
        {
            Addresses = TorqueTestPlcAddresses.CreateForStation(stationNumber);
            _addressesStationNumber = stationNumber;

            // 已装网关时单次 volatile 快照替换原子换表（杜绝“新表×旧站号”窗口）；
            // plc 与当前客户端同源时（热重载仅换实例）不重建，避免拆包/重包竞态
            _plcAccessGuard?.UpdateAddressTable(TorqueTestPlcAddressTable.Create(stationNumber));
        }

        UpdatePlcClient(plc);
    }

    /// <inheritdoc />
    public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
        => PushRunParametersToPlcAsync(cancellationToken);

    /// <summary>
    /// 本工位 L 区报警位监视点（供硬件报警检测服务周期读取）。
    /// 每次读取按当前 <see cref="Addresses"/> 重建，故热重载改站号后地址偏移即时生效；
    /// 等级映射：急停/伺服=Error（停留更久、附确认），回原点/光栅屏蔽/物料未取出=Warning（短暂提醒）。
    /// 触发方式由本模块按信号语义声明：五位均为保持型高电平（与旧程序 GetPLCAlarm 一致——
    /// 标志为真期间持续重报），框架不假定上升沿。
    /// 物料未取出无法复位（L128..）：PLC 在回原时检测到物料就置位，物料取走后复位，
    /// 因此客户端只监视不再去写它（卡片随位消失自动收起）。
    /// </summary>
    public IReadOnlyList<HardwareAlarmPoint> GetHardwareAlarmPoints()
    {
        TorqueTestPlcAddresses a = Addresses;
        return
        [
            new HardwareAlarmPoint(nameof(a.EmergencyStopAlarmAddr), a.EmergencyStopAlarmAddr, HwAlarmLevel.Error, "急停报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.ServoAlarmAddr), a.ServoAlarmAddr, HwAlarmLevel.Error, "伺服报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.BackToOriginAlarmAddr), a.BackToOriginAlarmAddr, HwAlarmLevel.Warning, "回原点报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.GratingShieldingAlarmAddr), a.GratingShieldingAlarmAddr, HwAlarmLevel.Warning, "光栅屏蔽报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.MaterialNotRemovedAlarmAddr), a.MaterialNotRemovedAlarmAddr, HwAlarmLevel.Warning, "物料未取出无法复位报警", HwAlarmTrigger.HighLevel),
        ];
    }

    /// <summary>状态机状态名本地化（模块负责，共享主页仅消费 <see cref="CurrentStateDisplayName"/>）</summary>
    private static string LocalizeState(string state) => state switch
    {
        TorqueTestStates.Wait => LanguageManager.Instance["STV_State_Wait"],
        TorqueTestStates.SequenceCheck => LanguageManager.Instance["STV_State_SequenceCheck"],
        TorqueTestStates.StartZeroCheck => LanguageManager.Instance["STV_State_StartZeroCheck"],
        TorqueTestStates.RunPositive => LanguageManager.Instance["STV_State_RunPositive"],
        TorqueTestStates.RunNegative => LanguageManager.Instance["STV_State_RunNegative"],
        TorqueTestStates.Completed => LanguageManager.Instance["STV_State_Completed"],
        TorqueTestStates.EmergencyStop => LanguageManager.Instance["STV_State_EmergencyStop"],
        _ => state,
    };

    #endregion

    /// <summary>当前绑定快照（采集器名称 + 有序通道 Id 数组；volatile 引用替换保证线程可见）</summary>
    private sealed record BindingSnapshot(string CollectorName, string[] Channels);
}
