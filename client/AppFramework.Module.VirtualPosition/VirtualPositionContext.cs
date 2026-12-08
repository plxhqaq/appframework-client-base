// ============================================================================
//  文件：VirtualPositionContext.cs
//  说明：虚位测试工位上下文（每工位独立实例，数据隔离；结构承 TorqueTestContext，但为三段测试）。
//        职责：
//        - 持有工位信息、测试档案、当前结果与 PLC 地址表（配置驱动，见 VirtualPositionPlcAddresses）
//        - 经通道数据源订阅（ICollectorChannelSource，虚位用 C2A4 采集卡：第 1 通道=X 主轴、
//          第 2 通道=Y 力值；帧数据已为换算后物理值），在帧回调中按相位（Go/Back/Go2）分流收集，
//          完成原点/角度突变过滤、传感器超量程保护、力值上限提前回程与角度间隔分组收集
//        - 组装 Go/Back/Go2/Total 曲线供数据处理引擎执行；下降沿/拐点判定复用 Data.Processing 工具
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
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition;

/// <summary>
/// 虚位测试工位上下文。由 <see cref="VirtualPositionStateMachineFactory.CreateStationContext"/> 按工位创建
/// （经编排层的每工位 DI 状态容器以 Scoped 服务激活，G7-7 选项②），
/// 各状态类通过构造函数共享同一实例（数据天然隔离于其他工位）。
/// 同时实现 <see cref="IStationRuntime"/>，供编排层/扫码路由/共享主页面向抽象消费。
/// </summary>
public sealed class VirtualPositionContext : IStationRuntime, IHardwareAlarmProvider, IScanStepHost
{
    /// <summary>本上下文所属测试模块 ID</summary>
    public const string ModuleIdValue = "VirtualPosition";

    private readonly object _dataLock = new();

    // 去程/回程缓冲（X=角度，Y=力值）
    private readonly List<double> _goX = [];
    private readonly List<double> _goY = [];
    private readonly List<double> _backX = [];
    private readonly List<double> _backY = [];
    private readonly List<double> _go2X = [];
    private readonly List<double> _go2Y = [];

    // 角度间隔分组状态（当前收集阶段有效）
    private double _groupStart;
    private double _groupSum;
    private int _groupCount;
    private double? _lastX;

    private volatile bool _collecting;
    private volatile CollectPhase _phase;
    private volatile bool _emergencyRequested;
    private volatile bool _earlyReturnRequested;
    private volatile bool _earlyReturnNotified;
    private volatile bool _returnLowTorqueRequested;
    private volatile bool _returnLowTorqueNotified;

    private volatile bool _zeroCheckMonitoring;
    private readonly ConcurrentQueue<(double X, double Y)> _zeroCheckSamples = new();

    private IMultiChannelSubscription? _channelSubscription;
    private volatile BindingSnapshot? _binding;
    private volatile IPlcClient _plcClient;
    private PlcAccessGuard? _plcAccessGuard;
    private int _addressesStationNumber;

    /// <summary>数据收集相位（三段：去程 Go / 回程 Back / 二次去程 Go2）。</summary>
    private enum CollectPhase
    {
        Go,
        Back,
        Go2,
    }

    /// <summary>当前相位对应的 (X,Y) 缓冲（需在 <c>_dataLock</c> 内调用）。</summary>
    private (List<double> Xs, List<double> Ys) CurrentBuffers => _phase switch
    {
        CollectPhase.Back => (_backX, _backY),
        CollectPhase.Go2 => (_go2X, _go2Y),
        _ => (_goX, _goY),
    };

    /// <param name="stationNumber">工位号（从 1 开始）</param>
    /// <param name="stationName">工位名称（状态机名称）</param>
    /// <param name="profileName">测试档案名称</param>
    /// <param name="plcClient">该工位使用的 PLC 客户端</param>
    public VirtualPositionContext(int stationNumber, string stationName, string profileName, IPlcClient plcClient)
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

    /// <summary>当前测试档案名称</summary>
    public string ProfileName { get; set; }

    /// <summary>当前测试档案</summary>
    public TestProfile? Profile { get; set; }

    /// <summary>
    /// 外部准入校验（组合根注入；null = 未接入集成层，序列号校验只走本地档案规则）。
    /// 端点选择由本模块描述符的绑定声明决定（Mes 过漏站 TestPermit193），由工厂在创建上下文时写入。
    /// </summary>
    public IScanExternalValidation? ExternalValidation { get; init; }

    /// <summary>重测限制闸口（组合根注入；null = 未接入，扫码校验不做重测限制判定）。</summary>
    public IRetestLimitGate? RetestLimitGate { get; init; }

    /// <summary>本次测试的数据链图执行结果；写入时触发 <see cref="ResultUpdated"/></summary>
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

    /// <summary>本次测试开始时间</summary>
    public DateTime? TestStartedAt { get; set; }

    /// <summary>本次测试完成时间</summary>
    public DateTime? TestFinishedAt { get; set; }

    /// <summary>错误信息。非空写入即上报 <see cref="ErrorReported"/>。</summary>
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

    /// <summary>该工位使用的 PLC 客户端</summary>
    public IPlcClient PlcClient => _plcClient;

    /// <summary>更新工位 PLC 客户端（热重载即时生效；已装权限表时重新包一层读写网关）。</summary>
    public void UpdatePlcClient(IPlcClient plcClient)
    {
        ArgumentNullException.ThrowIfNull(plcClient);
        if (_plcAccessGuard is { AddressTable: { } table })
        {
            _plcAccessGuard = new PlcAccessGuard(plcClient, table);
            _plcClient = _plcAccessGuard;
        }
        else
        {
            _plcClient = plcClient;
        }
    }

    /// <summary>模块侧声明的 PLC 地址权限表（赋值即安装/原子替换 <see cref="PlcAccessGuard"/> 快照）。</summary>
    public IPlcAddressTable? AddressTable
    {
        get => _plcAccessGuard?.AddressTable;
        set
        {
            if (value is null)
            {
                return;
            }

            IPlcClient inner = _plcAccessGuard ?? _plcClient;
            _plcAccessGuard = new PlcAccessGuard(inner, value);
            _plcClient = _plcAccessGuard;
        }
    }

    /// <summary>PLC 地址表（配置驱动，可覆盖）</summary>
    public VirtualPositionPlcAddresses Addresses { get; set; } = new();

    #endregion

    #region 档案参数下发

    /// <summary>
    /// 向 PLC 下发当前档案的测试运行参数，对应旧程序 LoadArchiveParams。
    /// 换算口径与旧程序一致：启始/终止角度按档案原值下发（不乘减速比），四路速度乘电机减速比换算到电机侧；
    /// 浮点寄存器一律先转 float（与旧程序 (float) 强转一致，避免写成 double 多占寄存器）。
    /// 减速比分母为 0 时按 1 处理。Profile 为空（无档案工位）时跳过。
    /// </summary>
    public async Task PushRunParametersToPlcAsync(CancellationToken cancellationToken = default)
    {
        TestProfile? profile = Profile;
        if (profile is null)
        {
            return;
        }

        if (profile.ModuleSection is not VirtualPositionProfileSection run)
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

    private volatile bool _preemptiveArmed;
    private volatile bool _startFromPreemptive;

    // 抢占领取来源（由扫码路由经 AttachPreemptiveClaimSource 注入；G6-10/A3b 取代原公开可写委托字段）
    private IPreemptiveClaimSource? _preemptiveClaimSource;

    /// <inheritdoc />
    public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source) => _preemptiveClaimSource = source;

    /// <summary>校验通过的序列号</summary>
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

    /// <summary>序列号变更事件</summary>
    public event EventHandler? SerialNumberChanged;

    /// <summary>
    /// 扫码等待超时(ms)；0 = 不限时（默认）。
    /// 开自动扫码时由扫码路由对齐为枪侧触发超时（两者共用一个时间），未开则保持默认值。
    /// </summary>
    public int ScanTimeoutMs { get; set; } = 0;

    /// <summary>写入挂起条码</summary>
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
            await FireEventAsync(VirtualPositionEvents.BarcodeVerified).ConfigureAwait(false);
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

        await FireEventAsync(VirtualPositionEvents.BarcodeInvalid).ConfigureAwait(false);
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
    /// <item>11 → PlcStarted=true，允许触发 <see cref="VirtualPositionEvents.BarcodeVerified"/> 进清零检查</item>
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
        AppLogger.Debug($"[{StationName}] 序列号校验通过，等待 PLC 采集标志(11) 发起清零检查", "VirtualPosition", category: LogCategory.Test);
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
                    AppLogger.Warn($"[{StationName}] 等 11 期间采集标志读取失败，继续重试：{ex.Message}", "VirtualPosition", category: LogCategory.Test);
                }

                await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (collectFlag == 11 || collectFlag == 1)
            {
                AppLogger.Debug($"[{StationName}] 收到 PLC 采集标志 {collectFlag}，进入清零检查", "VirtualPosition", category: LogCategory.Test);
                return (true, null);
            }

            await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        // 被转换事件打断（清空/重置/重设序列号等）：不触发 BarcodeVerified
        return (false, null);
    }

    #endregion

    #region 采集保护参数

    /// <summary>传感器力值量程保护值；|Y| 达到该值时触发急停保护。</summary>
    public double SensorTorqueRange { get; set; } = double.PositiveInfinity;

    /// <summary>传感器超量程保护已触发</summary>
    public bool EmergencyRequested => _emergencyRequested;

    /// <summary>力值达到提前回程阈值</summary>
    public bool EarlyReturnRequested => _earlyReturnRequested;

    /// <summary>回程力值跌至保护下限（旧虚位 StateRunStateNegative.CheckTorque：TestRunNegFlag=1 提前反向）</summary>
    public bool ReturnLowTorqueRequested => _returnLowTorqueRequested;

    /// <summary>重置保护请求标志（新一轮测试周期进入清零检查时调用）</summary>
    public void ResetProtectionState()
    {
        _emergencyRequested = false;
        _earlyReturnRequested = false;
        _earlyReturnNotified = false;
        _returnLowTorqueRequested = false;
        _returnLowTorqueNotified = false;
    }

    /// <summary>单阶段轮询超时上限(ms)，超时转急停</summary>
    public int RunTimeoutMs { get; set; } = 600_000;

    /// <summary>PLC 采集标志轮询间隔(ms)</summary>
    public int PollIntervalMs { get; set; } = 100;

    /// <summary>PLC 连续读取失败上限（达到后转急停）</summary>
    public int MaxConsecutiveReadFailures { get; set; } = 5;

    #endregion

    #region 清零检查监视

    /// <summary>开始清零检查监视：清空监视缓冲并开启样本入队。</summary>
    public void StartZeroCheckMonitoring()
    {
        while (_zeroCheckSamples.TryDequeue(out _))
        {
        }
        _zeroCheckMonitoring = true;
    }

    /// <summary>停止清零检查监视</summary>
    public void StopZeroCheckMonitoring()
    {
        _zeroCheckMonitoring = false;
    }

    /// <summary>取出一条清零检查监视样本</summary>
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

    /// <summary>所属状态机实例（工厂构建后注入）</summary>
    internal IStateMachine? Machine { get; private set; }

    internal void AttachMachine(IStateMachine machine)
    {
        Machine = machine;
    }

    /// <summary>向所属状态机投递触发事件</summary>
    internal Task FireEventAsync(string eventName)
    {
        IStateMachine? machine = Machine;
        return machine is null ? Task.CompletedTask : machine.TriggerEventAsync(eventName);
    }

    #endregion

    #region 数据收集

    /// <summary>开始去程收集（新一轮测试起点）：清空 Go/Back/Go2 缓冲并重置分组状态，相位置 Go</summary>
    public void StartGoCollection()
    {
        lock (_dataLock)
        {
            _goX.Clear();
            _goY.Clear();
            _backX.Clear();
            _backY.Clear();
            _go2X.Clear();
            _go2Y.Clear();
            ResetGroupState();
            _phase = CollectPhase.Go;
            _collecting = true;
            _emergencyRequested = false;
            _earlyReturnRequested = false;
            _earlyReturnNotified = false;
            _returnLowTorqueRequested = false;
            _returnLowTorqueNotified = false;
        }
    }

    /// <summary>开始回程收集：清空 Back 缓冲并重置分组状态，相位置 Back</summary>
    public void StartBackCollection()
    {
        lock (_dataLock)
        {
            _backX.Clear();
            _backY.Clear();
            ResetGroupState();
            _phase = CollectPhase.Back;
            _collecting = true;
            _returnLowTorqueRequested = false;
            _returnLowTorqueNotified = false;
        }
    }

    /// <summary>开始二次去程收集：清空 Go2 缓冲并重置分组状态，相位置 Go2（虚位第三段）</summary>
    public void StartGo2Collection()
    {
        lock (_dataLock)
        {
            _go2X.Clear();
            _go2Y.Clear();
            ResetGroupState();
            _phase = CollectPhase.Go2;
            _collecting = true;
            _returnLowTorqueRequested = false;
            _returnLowTorqueNotified = false;
        }
    }

    /// <summary>停止收集：提交当前角度分组末组，后续数据忽略。</summary>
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

    /// <summary>去程曲线线程安全快照（含未提交分组均值）。</summary>
    public (double[] Xs, double[] Ys) GetGoSnapshot()
    {
        lock (_dataLock)
        {
            int baseCount = _goX.Count;
            double pendingX = 0, pendingY = 0;
            bool hasPending = false;
            if (_collecting && _phase == CollectPhase.Go && _groupCount >= 1)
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

    /// <summary>回程曲线线程安全快照（含未提交分组均值）。</summary>
    public (double[] Xs, double[] Ys) GetBackSnapshot()
    {
        lock (_dataLock)
        {
            int baseCount = _backX.Count;
            double pendingX = 0, pendingY = 0;
            bool hasPending = false;
            if (_collecting && _phase == CollectPhase.Back && _groupCount >= 1)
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

    /// <summary>二次去程曲线线程安全快照（含未提交分组均值）。</summary>
    public (double[] Xs, double[] Ys) GetGo2Snapshot()
    {
        lock (_dataLock)
        {
            int baseCount = _go2X.Count;
            double pendingX = 0, pendingY = 0;
            bool hasPending = false;
            if (_collecting && _phase == CollectPhase.Go2 && _groupCount >= 1)
            {
                pendingX = _groupStart;
                pendingY = _groupSum / _groupCount;
                hasPending = true;
            }

            double[] xs = new double[baseCount + (hasPending ? 1 : 0)];
            double[] ys = new double[xs.Length];
            _go2X.CopyTo(xs);
            _go2Y.CopyTo(ys);
            if (hasPending)
            {
                xs[baseCount] = pendingX;
                ys[baseCount] = pendingY;
            }
            return (xs, ys);
        }
    }

    /// <summary>提交当前角度分组的均值</summary>
    private void FlushGroup()
    {
        if (_groupCount >= 1)
        {
            (List<double> xs, List<double> ys) = CurrentBuffers;
            xs.Add(_groupStart);
            ys.Add(_groupSum / _groupCount);
        }
        _groupCount = 0;
        _groupSum = 0;
    }

    /// <summary>
    /// 确保已通过通道数据源订阅采样（幂等）。绑定通道不足 2 个时不订阅。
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
            AppLogger.Warn($"工位 {StationName} 绑定的数据通道不足 2 个，跳过通道数据订阅", "VirtualPosition", category: LogCategory.Config);
            return;
        }

        _binding = new BindingSnapshot(binding.CollectorName, binding.Channels.ToArray());
        _channelSubscription = source.Subscribe(binding.CollectorName, binding.Channels, OnChannelFrame);
    }

    /// <summary>更新通道绑定（实时重绑）。</summary>
    public void UpdateChannelBinding(string collectorName, IReadOnlyList<string> channels)
    {
        _binding = new BindingSnapshot(collectorName, channels.ToArray());
        _channelSubscription?.Update(collectorName, channels);
    }

    /// <summary>当前绑定的采集器名称</summary>
    public string? BoundCollectorName => _binding?.CollectorName;

    /// <summary>当前绑定的有序通道 Id 列表</summary>
    public IReadOnlyList<string> BoundChannels => _binding?.Channels ?? [];

    /// <summary>取消通道数据源订阅</summary>
    public void Unsubscribe()
    {
        _channelSubscription?.Dispose();
        _channelSubscription = null;
    }

    /// <summary>
    /// 通道帧回调：帧内逐采样点 → 原点/突变过滤 → 传感器保护/力值上限检测
    /// → 角度间隔分组收集（等价移植旧数据路径）。在通道数据源分发线程执行。
    /// </summary>
    internal void OnChannelFrame(ChannelFrame frame)
    {
        bool collecting = _collecting;
        bool monitoring = _zeroCheckMonitoring;
        if (!collecting && !monitoring)
        {
            return;
        }

        // 采集参数快照（档案可在测试间隙被编辑，读时取最新；无段时取档案段默认档）
        VirtualPositionProfileSection? run = RunSettings;
        double degInterval = run?.DegInterval ?? 0.1;
        bool ignoreOrigin = run?.IsIgnoreOrigin ?? true;
        bool ignoreMutation = run?.IsIgnoreMutationAngle ?? false;
        double mutationInterval = run?.AngleMutationInterval ?? 0.2;

        bool torqueCheckEnabled = run is not null && run.TorqueChecked;
        double earlyReturnThreshold = run is null
            ? double.PositiveInfinity
            : run.TorqueLimitHigh * run.TorqueLimitPercentHigh;
        // 回程低限保护阈值（旧虚位 StateRunStateNegative.CheckTorque）
        double returnLowThreshold = run is null
            ? double.NegativeInfinity
            : run.TorqueLimitLow * run.TorqueLimitPercentLow;

        lock (_dataLock)
        {
            foreach (double[] values in frame.Samples)
            {
                if (values.Length < 2)
                {
                    continue;
                }

                double x = values[0];
                double y = values[1];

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

                if (ignoreOrigin && x == 0 && y == 0)
                {
                    continue;
                }

                if (ignoreMutation && _lastX.HasValue && Math.Abs(x - _lastX.Value) > mutationInterval)
                {
                    _lastX = x;
                    continue;
                }

                if (CheckSensorRange(y))
                {
                    continue;
                }

                if (torqueCheckEnabled)
                {
                    // 去程只认上限（提前回程）、回程只认下限（提前反向）；Go2 不参与扭矩检查，与旧虚位一致
                    if (_phase == CollectPhase.Go && y >= earlyReturnThreshold)
                    {
                        _earlyReturnRequested = true;
                    }
                    else if (_phase == CollectPhase.Back && y <= returnLowThreshold)
                    {
                        _returnLowTorqueRequested = true;
                    }
                }

                (List<double> xs, List<double> ys) = CurrentBuffers;

                if (degInterval > 0)
                {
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
                    xs.Add(x);
                    ys.Add(y);
                }

                _lastX = x;
            }
        }
    }

    /// <summary>传感器超量程保护检查：|y| 达到量程时置位急停请求并记录错误信息。</summary>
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

    /// <summary>已通知 PLC 提前回程（避免重复写标志）</summary>
    internal bool TryMarkEarlyReturnNotified()
    {
        if (_earlyReturnNotified)
        {
            return false;
        }
        _earlyReturnNotified = true;
        return true;
    }

    /// <summary>已通知 PLC 回程低限提前反向（避免重复写标志）</summary>
    internal bool TryMarkReturnLowTorqueNotified()
    {
        if (_returnLowTorqueNotified)
        {
            return false;
        }
        _returnLowTorqueNotified = true;
        return true;
    }

    #endregion

    #region 曲线组装

    /// <summary>去程数据点数量</summary>
    public int GoPointCount { get { lock (_dataLock) return _goX.Count; } }

    /// <summary>回程数据点数量</summary>
    public int BackPointCount { get { lock (_dataLock) return _backX.Count; } }

    /// <summary>二次去程数据点数量</summary>
    public int Go2PointCount { get { lock (_dataLock) return _go2X.Count; } }

    /// <summary>组装去程曲线</summary>
    public CurveData BuildGoCurve()
    {
        lock (_dataLock)
        {
            FlushGroup();
            return new CurveData([.. _goX], [.. _goY]);
        }
    }

    /// <summary>组装回程曲线</summary>
    public CurveData BuildBackCurve()
    {
        lock (_dataLock)
        {
            FlushGroup();
            return new CurveData([.. _backX], [.. _backY]);
        }
    }

    /// <summary>组装二次去程曲线（虚位第三段）</summary>
    public CurveData BuildGo2Curve()
    {
        lock (_dataLock)
        {
            FlushGroup();
            return new CurveData([.. _go2X], [.. _go2Y]);
        }
    }

    /// <summary>组装全程曲线（去程 + 回程 + 二次去程 顺序拼接）</summary>
    public CurveData BuildTotalCurve()
    {
        lock (_dataLock)
        {
            FlushGroup();
            int total = _goX.Count + _backX.Count + _go2X.Count;
            double[] x = new double[total];
            double[] y = new double[total];
            _goX.CopyTo(x, 0);
            _goY.CopyTo(y, 0);
            _backX.CopyTo(x, _goX.Count);
            _backY.CopyTo(y, _goX.Count);
            _go2X.CopyTo(x, _goX.Count + _backX.Count);
            _go2Y.CopyTo(y, _goX.Count + _backY.Count);
            return new CurveData(x, y);
        }
    }

    #endregion

    #region IStationRuntime 实现

    /// <inheritdoc />
    public string ModuleId => ModuleIdValue;

    /// <inheritdoc />
    public object? ModuleProfileSection => Profile?.ModuleSection;

    /// <summary>当前档案的虚位测试段</summary>
    public VirtualPositionProfileSection? RunSettings => Profile?.ModuleSection as VirtualPositionProfileSection;

    /// <inheritdoc />
    public IStateMachine StateMachine => Machine!;

    /// <inheritdoc />
    public bool IsIdle
    {
        get
        {
            string state = Machine?.CurrentState ?? string.Empty;
            return state == VirtualPositionStates.Wait;
        }
    }

    /// <inheritdoc />
    public bool IsTesting
    {
        get
        {
            string state = Machine?.CurrentState ?? string.Empty;
            return state is VirtualPositionStates.StartZeroCheck
                or VirtualPositionStates.RunPositive
                or VirtualPositionStates.RunNegative
                or VirtualPositionStates.RunPositiveBack;
        }
    }

    /// <inheritdoc />
    public RuntimePhase GetPhase(string stateName) => stateName switch
    {
        VirtualPositionStates.Wait => RuntimePhase.Idle,
        VirtualPositionStates.SequenceCheck => RuntimePhase.BarcodeCheck,
        VirtualPositionStates.RunPositive => RuntimePhase.RunForward,
        VirtualPositionStates.Completed => RuntimePhase.Completed,
        _ => RuntimePhase.Other
    };

    /// <inheritdoc />
    public Task StartFromIdleAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(VirtualPositionEvents.Start);

    /// <inheritdoc />
    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        if (IsInLockWindow(state))
        {
            return Task.CompletedTask;
        }

        SetPendingBarcode(barcode);
        return state switch
        {
            VirtualPositionStates.Wait => FireEventAsync(VirtualPositionEvents.Start),
            _ => Task.CompletedTask,
        };
    }

    /// <inheritdoc />
    public async Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        if (IsInLockWindow(state))
        {
            return;
        }

        TakePendingBarcode();
        SerialNumber = null;

        await TryWriteScanFlagAsync(0, cancellationToken).ConfigureAwait(false);

        if (state == VirtualPositionStates.SequenceCheck)
        {
            await FireEventAsync(VirtualPositionEvents.Reset).ConfigureAwait(false);
        }
    }

    /// <summary>当前状态是否处于锁窗（禁止清空/覆盖序列号）。</summary>
    private static bool IsInLockWindow(string state) =>
        state is VirtualPositionStates.StartZeroCheck
            or VirtualPositionStates.RunPositive
            or VirtualPositionStates.RunNegative
            or VirtualPositionStates.RunPositiveBack
            or VirtualPositionStates.Completed;

    /// <summary>尽力写 PLC 扫码完成标志（PLC 离线/写失败降级忽略）</summary>
    private async Task TryWriteScanFlagAsync(ushort value, CancellationToken cancellationToken)
    {
        try
        {
            await PlcClient.WriteAsync<ushort>(Addresses.ScanFlagAddr, value, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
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
        (double[] go2X, double[] go2Y) = GetGo2Snapshot();
        List<LiveCurveSnapshot> curves = [];
        if (goX.Length > 0)
        {
            curves.Add(new LiveCurveSnapshot("Go", "#F5222D", "STV_GoCurve", goX, goY));
        }
        if (backX.Length > 0)
        {
            curves.Add(new LiveCurveSnapshot("Back", "#1677FF", "STV_BackCurve", backX, backY));
        }
        if (go2X.Length > 0)
        {
            curves.Add(new LiveCurveSnapshot("Go2", "#FA8C16", "STV_Go2Curve", go2X, go2Y));
        }
        return curves;
    }

    /// <inheritdoc />
    public bool IsScanAwaitingState(string stateName) => stateName == VirtualPositionStates.SequenceCheck;

    /// <summary>本轮序列号校验是否源自抢占领取。</summary>
    public bool IsStartFromPreemptive => _startFromPreemptive;

    /// <inheritdoc />
    public async Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        _preemptiveArmed = true;
        await TryWriteScanFlagAsync(1, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        _preemptiveArmed = false;
        TakePendingBarcode();
        await TryWriteScanFlagAsync(0, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void ResetPreemptiveFlags()
    {
        _preemptiveArmed = false;
        _startFromPreemptive = false;
    }

    /// <inheritdoc />
    public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(VirtualPositionEvents.BarcodeInvalid);

    /// <inheritdoc />
    public async Task OnStationStartedAsync(CancellationToken cancellationToken)
    {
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
        if ((Machine?.CurrentState ?? string.Empty) != VirtualPositionStates.Wait)
        {
            return;
        }

        ushort collectFlag = await _plcClient
            .ReadAsync<ushort>(Addresses.CollectFlagAddr, cancellationToken)
            .ConfigureAwait(false);

        if (collectFlag == 11)
        {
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
                await FireEventAsync(VirtualPositionEvents.Start).ConfigureAwait(false);
                return;
            }

            AppLogger.Debug($"工位 {StationName} 待机检测到 PLC 请求开始(11)，发起序列号校验流程", "Station", category: LogCategory.Test);
            await FireEventAsync(VirtualPositionEvents.Start).ConfigureAwait(false);
        }
        else if (collectFlag == 1)
        {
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
            await FireEventAsync(VirtualPositionEvents.PlcGoStarted).ConfigureAwait(false);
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
            Addresses = VirtualPositionPlcAddresses.CreateForStation(stationNumber);
            _addressesStationNumber = stationNumber;

            _plcAccessGuard?.UpdateAddressTable(VirtualPositionPlcAddressTable.Create(stationNumber));
        }

        UpdatePlcClient(plc);
    }

    /// <inheritdoc />
    public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
        => PushRunParametersToPlcAsync(cancellationToken);

    /// <summary>
    /// 本工位 L 区报警位监视点（供硬件报警检测服务周期读取）。
    /// 物料未取出无法复位（L128..）：PLC 在回原时检测到物料就置位、物料取走后复位，
    /// 客户端只监视不写它（卡片随位消失自动收起）。
    /// </summary>
    public IReadOnlyList<HardwareAlarmPoint> GetHardwareAlarmPoints()
    {
        VirtualPositionPlcAddresses a = Addresses;
        return
        [
            new HardwareAlarmPoint(nameof(a.EmergencyStopAlarmAddr), a.EmergencyStopAlarmAddr, HwAlarmLevel.Error, "急停报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.ServoAlarmAddr), a.ServoAlarmAddr, HwAlarmLevel.Error, "伺服报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.BackToOriginAlarmAddr), a.BackToOriginAlarmAddr, HwAlarmLevel.Warning, "回原点报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.GratingShieldingAlarmAddr), a.GratingShieldingAlarmAddr, HwAlarmLevel.Warning, "光栅屏蔽报警", HwAlarmTrigger.HighLevel),
            new HardwareAlarmPoint(nameof(a.MaterialNotRemovedAlarmAddr), a.MaterialNotRemovedAlarmAddr, HwAlarmLevel.Warning, "物料未取出无法复位报警", HwAlarmTrigger.HighLevel),
        ];
    }

    /// <summary>状态机状态名本地化</summary>
    private static string LocalizeState(string state) => state switch
    {
        VirtualPositionStates.Wait => LanguageManager.Instance["STV_State_Wait"],
        VirtualPositionStates.SequenceCheck => LanguageManager.Instance["STV_State_SequenceCheck"],
        VirtualPositionStates.StartZeroCheck => LanguageManager.Instance["STV_State_StartZeroCheck"],
        VirtualPositionStates.RunPositive => LanguageManager.Instance["STV_State_RunPositive"],
        VirtualPositionStates.RunNegative => LanguageManager.Instance["STV_State_RunNegative"],
        VirtualPositionStates.RunPositiveBack => LanguageManager.Instance["STV_State_RunPositiveBack"],
        VirtualPositionStates.Completed => LanguageManager.Instance["STV_State_Completed"],
        VirtualPositionStates.EmergencyStop => LanguageManager.Instance["STV_State_EmergencyStop"],
        _ => state,
    };

    #endregion

    /// <summary>当前绑定快照</summary>
    private sealed record BindingSnapshot(string CollectorName, string[] Channels);
}
