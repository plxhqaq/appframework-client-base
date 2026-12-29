// ============================================================================
//  文件：ServoPressContext.cs
//  说明：伺服压机工位上下文（每工位独立实例，数据隔离）。
//        职责：
//        - 持有工位身份/档案/结果/序列号，并作为 IStationRuntime 供编排层、
//          扫码路由与主页面向抽象消费；
//        - 解析本工位伺服压机（按工位绑定的压机实例名从统一硬件注册表取；未绑定/取不到时
//          回退工位绑定的 PLC，保持对改造前配置的兼容），装载地址权限表（PlcAccessGuard）做读写白名单校验；
//        - 从压机实例的 ParametersJson 反序列化「工位设备级设置段」
//          （非步序参数；设备安装/调试属性，不随档案切换而变），未配置时回退工位段内的旧参数；
//        - 持有采样器（双档轮询 + 逐步切片 + 曲线原始点）与参数下发器（变更检测）。
//        本模块无数据链：测试项由 ServoPressResultComposer 从逐步切片合成。
// ============================================================================

using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.Integration;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.ServoPress.Runtime;

/// <summary>
/// 伺服压机工位上下文。由 <see cref="ServoPressStateMachineFactory.CreateStationContext"/> 按工位创建
/// （经编排层的每工位 DI 状态容器以 Scoped 服务激活），各状态类通过构造函数共享同一实例。
/// </summary>
public sealed class ServoPressContext : IStationRuntime, IScanStepHost
{
    /// <summary>本上下文所属测试模块 ID（运行时抽象与档案分区的归属键）</summary>
    public const string ModuleIdValue = "ServoPress";

    /// <summary>主页实时曲线的数据源键（单条压力-位移曲线）</summary>
    public const string CurveKey = "Pressure";

    /// <summary>主页实时曲线的颜色（与压力主题一致）</summary>
    public const string CurveColorHex = "#F5222D";

    /// <summary>主页实时曲线图例资源键</summary>
    public const string CurveLabelKey = "SP_Curve_PressureDisplacement";

    private readonly IPlcManager _plcManager;
    private readonly IConfigManager _configManager;
    private readonly IHardwareRegistry? _hardwareRegistry;
    private readonly object _sectionLock = new();

    private ServoPressStationSection? _stationSection;
    private string? _loadedStationJson;
    private IServoPressDevice? _servoPressDevice;
    private IServoPressTransport? _transport;
    private IPlcClient? _plcClient;
    private PlcAccessGuard? _plcAccessGuard;
    private int _addressesStationNumber;
    private string? _pendingBarcode;
    private string? _serialNumber;
    private string? _errorMessage;
    private GraphExecutionResult? _currentResult;
    private volatile bool _preemptiveArmed;
    private IPreemptiveClaimSource? _preemptiveClaimSource;
    private long _lastIdlePollTimestamp;
    private int _idlePollBusy;

    /// <param name="stationNumber">工位号（从 1 开始）</param>
    /// <param name="stationName">工位名称（状态机名称）</param>
    /// <param name="profileName">测试档案名称</param>
    /// <param name="plcClientName">工位绑定的 PLC 连接名称（空 = 回退首个 PLC）</param>
    /// <param name="servoPressName">工位绑定的伺服压机实例名（空 = 未绑定，直接走 PLC 路径）</param>
    /// <param name="plcManager">PLC 管理器（按名称解析客户端）</param>
    /// <param name="configManager">配置管理器（读 StationSettings 的模块段 JSON）</param>
    /// <param name="hardwareRegistry">统一硬件注册表（取伺服压机实例；可空 = 仅 PLC 路径）</param>
    public ServoPressContext(
        int stationNumber,
        string stationName,
        string profileName,
        string? plcClientName,
        string? servoPressName,
        IPlcManager plcManager,
        IConfigManager configManager,
        IHardwareRegistry? hardwareRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(plcManager);
        ArgumentNullException.ThrowIfNull(configManager);

        StationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName ?? string.Empty;
        PlcClientName = plcClientName ?? string.Empty;
        ServoPressName = servoPressName ?? string.Empty;
        _plcManager = plcManager;
        _configManager = configManager;
        _hardwareRegistry = hardwareRegistry;
        _addressesStationNumber = stationNumber;

        _servoPressDevice = ResolveServoPress();
        if (_servoPressDevice is not null)
        {
            // 压机专用传输（XinjeHpfServoPressTransport）不再要求实现 IPlcClient
            _transport = _servoPressDevice.Transport;
            _plcClient = _transport as IPlcClient;
        }
        else
        {
            _plcClient = ResolvePlc();
            _transport = _plcClient;
        }
    }

    #region 工位与档案信息

    /// <summary>工位号（从 1 开始）</summary>
    public int StationNumber { get; }

    /// <summary>工位名称（与状态机同名）</summary>
    public string StationName { get; }

    /// <summary>当前测试档案名称（主页可切换，完成状态按此重载档案）</summary>
    public string ProfileName { get; set; }

    /// <summary>工位绑定的 PLC 连接名称（空 = 尚未绑定）</summary>
    public string PlcClientName { get; }

    /// <summary>工位绑定的伺服压机实例名（空 = 未绑定压机，走 PLC 路径）</summary>
    public string ServoPressName { get; }

    /// <summary>
    /// 本工位使用的伺服压机设备（未绑定/注册表未注册时 null）。
    /// 设备参数（<see cref="IServoPressDevice.ParametersJson"/>）与调试页均经它读取。
    /// </summary>
    public IServoPressDevice? ServoPressDevice => _servoPressDevice;

    /// <summary>当前测试档案（工厂创建时加载，档案切换时刷新）</summary>
    public TestProfile? Profile { get; set; }

    /// <summary>数据链执行引擎（组合根注入；测试可传自定义/空注册表引擎）。</summary>
    public ProcessingGraphEngine? GraphEngine { get; init; }

    /// <summary>最近一次结果评估（压机侧结果/NG 码/判定来源/稳态来源等）。</summary>
    public ServoPressEvaluation? LastEvaluation { get; set; }

    /// <summary>运行期中止原因（超时/通讯中断/触发失败/用户终止；压机 NG 由快照判定，不写此项）。</summary>
    public string? AbortReason { get; set; }

    /// <summary>档案是否已成功下发并校验（武装前置条件）。</summary>
    public bool ProfileDownloaded { get; set; }

    /// <summary>当前触发联锁/等待提示（主页/调试页显示）。</summary>
    public string TriggerStatusText { get; set; } = string.Empty;

    /// <summary>
    /// 外部准入校验（组合根注入；null = 未接入集成层，序列号校验只走本地档案规则）。
    /// 端点选择由本模块描述符的绑定声明决定（Mes 过漏站 TestPermit193），由工厂在创建上下文时写入。
    /// </summary>
    public IScanExternalValidation? ExternalValidation { get; init; }

    /// <summary>重测限制闸口（组合根注入；null = 未接入，扫码校验不做重测限制判定）。</summary>
    public IRetestLimitGate? RetestLimitGate { get; init; }

    /// <summary>当前档案的步序段（无档案/无段时为 null）</summary>
    public ServoPressProfileSection? RunSettings => Profile?.ModuleSection as ServoPressProfileSection;

    /// <inheritdoc />
    public object? ModuleProfileSection => Profile?.ModuleSection;

    /// <summary>
    /// 工位设备级设置段（非步序参数；设备级、不随档案走）。
    /// 首次访问时从 <see cref="StationSettings"/> 的 <c>ModuleSectionJson</c> 反序列化，
    /// 面板保存后由 <see cref="ReloadStationSection"/> 刷新。
    /// </summary>
    public ServoPressStationSection StationSection
    {
        get
        {
            lock (_sectionLock)
            {
                string? currentJson = _servoPressDevice?.ParametersJson;
                if (_stationSection is null || !ReferenceEquals(currentJson, _loadedStationJson))
                {
                    _stationSection = LoadStationSection();
                    _loadedStationJson = currentJson;
                }
                return _stationSection;
            }
        }
    }

    /// <summary>采样器（Running 状态驱动，主页/结果合成读取快照与曲线）</summary>
    public ServoPressSampler Sampler { get; } = new();

    /// <summary>参数下发器（Download 状态驱动；含地址级变更检测缓存）</summary>
    public ServoPressParameterWriter ParameterWriter { get; } = new();

    /// <summary>最近一次参数下发报告（主页/调试面板显示）</summary>
    public ServoPressDownloadReport LastDownloadReport => ParameterWriter.LastReport;

    /// <summary>参数下发进度（下载状态写入，主页可显示百分比；null = 未在下发）</summary>
    public ServoPressDownloadProgress? DownloadProgress { get; set; }

    /// <summary>最近一次采样快照（主页底部关键结果项的数据源）</summary>
    public ServoPressSnapshot LatestSnapshot => Sampler.Current;

    /// <summary>本次测试的数据链图执行结果（完成状态由合成器写入）；写入时触发 <see cref="ResultUpdated"/></summary>
    public GraphExecutionResult? CurrentResult
    {
        get => _currentResult;
        set
        {
            _currentResult = value;
            ResultUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>本次测试开始时间（参数下发完成、进入 Running 的时刻）</summary>
    public DateTime? TestStartedAt { get; set; }

    /// <summary>本次测试完成时间（结果收尾时刻；持久化按其落库与分目录）</summary>
    public DateTime? TestFinishedAt { get; set; }

    /// <summary>
    /// 错误信息（PLC 未连接/下发失败/故障码/超时等）。非空写入即上报 <see cref="ErrorReported"/>
    /// （供组合根桥接居中弹窗）；设 null（各状态复位）不触发。
    /// </summary>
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

    /// <summary>步骤间/采样轮询间隔(ms)（取工位设置段，缺省 100）</summary>
    public int PollIntervalMs => Math.Max(5, StationSection.SignalPollIntervalMs);

    #endregion

    #region PLC 解析与地址权限

    /// <summary>
    /// 该工位使用的 PLC 客户端（已装地址权限表时为 <see cref="PlcAccessGuard"/> 包装实例）。
    /// 未绑定 PLC 时为 null（状态机各状态按未连接处理，主页显示"未连接"）。
    /// 仅供跨模块编排契约（<c>IStationRuntime.PlcClient</c>）与地址权限网关使用；
    /// 压机业务逻辑请改用 <see cref="Transport"/>。
    /// </summary>
    public IPlcClient? PlcClient => _plcClient;

    /// <summary>
    /// 本工位压机通讯传输（= PLC 客户端的压机读写子集视图）。
    /// 采样器/参数下发器/状态机/调试页一律经此取用，不再直接依赖 <c>IPlcClient</c>；
    /// 装地址权限表时同样命中 <see cref="PlcAccessGuard"/> 白名单校验。
    /// </summary>
    public IServoPressTransport? Transport => _transport ?? _plcClient;

    /// <summary>
    /// 模块侧声明的 PLC 地址权限表（可空：不声明 = 读写直通）。
    /// 赋值即安装/原子替换 <see cref="PlcAccessGuard"/> 快照；权限为代码内固定属性，不进档案。
    /// </summary>
    public IPlcAddressTable? AddressTable
    {
        get => _plcAccessGuard?.AddressTable;
        set
        {
            if (value is null || _plcClient is null)
            {
                return;
            }

            IPlcClient inner = _plcAccessGuard ?? _plcClient;
            _plcAccessGuard = new PlcAccessGuard(inner, value);
            _plcClient = _plcAccessGuard;
            if (_servoPressDevice is null)
            {
                _transport = _plcClient;
            }
        }
    }

    /// <summary>更新工位 PLC 客户端（热重载即时生效；已声明地址表时自动重新包一层网关）</summary>
    /// <param name="plcClient">新的 PLC 客户端</param>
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
        if (_servoPressDevice is null)
        {
            _transport = _plcClient;
        }
    }

    /// <summary>
    /// 按工位绑定的伺服压机实例名从统一硬件注册表解析（未绑定或注册表中无该实例时返回 null，
    /// 由调用方回退到 PLC 路径——旧配置只填了 PlcName，升级后仍能正常跑）。
    /// </summary>
    private IServoPressDevice? ResolveServoPress()
    {
        if (ServoPressName.Length == 0 || _hardwareRegistry is null)
        {
            return null;
        }

        if (_hardwareRegistry.Get(HardwareCategory.ServoPress, ServoPressName) is IServoPressDevice device)
        {
            return device;
        }

        AppLogger.Warn(
            $"[{StationName}] 绑定的伺服压机「{ServoPressName}」不在硬件注册表，回退 PLC 路径",
            "ServoPress", category: LogCategory.Config);
        return null;
    }

    /// <summary>按工位绑定的 PLC 名称解析客户端：精确匹配失败/未绑定回退首个并记警告</summary>
    private IPlcClient? ResolvePlc()
    {
        if (PlcClientName.Length > 0)
        {
            IPlcClient? bound = _plcManager.GetOrDefault(PlcClientName);
            if (bound is not null)
            {
                return bound;
            }

            AppLogger.Warn(
                $"[{StationName}] 绑定的 PLC「{PlcClientName}」不在注册表，回退首个 PLC",
                "ServoPress", category: LogCategory.Config);
        }

        IReadOnlyDictionary<string, IPlcClient> all = _plcManager.GetAll();
        if (all.Count == 0)
        {
            return null;
        }

        if (all.Count > 1 && PlcClientName.Length == 0)
        {
            AppLogger.Warn(
                $"[{StationName}] 未绑定工位 PLC 且注册表发现 {all.Count} 个实例，按首个执行",
                "ServoPress", category: LogCategory.Config);
        }

        return all.Values.First();
    }

    #endregion

    #region 工位设备级设置段

    /// <summary>重新读取工位设备级设置段（面板保存 / PLC 重连 / 档案切换后调用）</summary>
    public void ReloadStationSection()
    {
        lock (_sectionLock)
        {
            _stationSection = null;
            _loadedStationJson = null;
        }
    }

    /// <summary>
    /// 取本工位的设备级设置段 JSON 并反序列化：唯一来源为压机实例的 ParametersJson（设备级参数随设备走）；
    /// 缺失（未配置）或解析失败时回退默认值。
    /// </summary>
    private ServoPressStationSection LoadStationSection()
    {
        try
        {
            string? json = _servoPressDevice?.ParametersJson;

            if (string.IsNullOrWhiteSpace(json))
            {
                ServoPressStationSection defaults = ServoPressStationSection.CreateDefault();
                ServoPressUnitContext.Update(defaults);
                ApplySectionRuntime(defaults);
                return defaults;
            }

            ServoPressStationSection section = JsonSerializer.Deserialize<ServoPressStationSection>(json)
                ?? ServoPressStationSection.CreateDefault();
            if (section.SchemaVersion < 2)
            {
                AppLogger.Warn(
                    $"[{StationName}] 检测到旧版（v{section.SchemaVersion}）压机参数，按 v2 参数表默认重建；旧值不自动写入压机，请从压机读取确认",
                    "ServoPress", category: LogCategory.Config);
            }
            section.Normalize();
            ServoPressUnitContext.Update(section);
            ApplySectionRuntime(section);
            return section;
        }
        catch (JsonException ex)
        {
            AppLogger.Warn(
                $"[{StationName}] 工位设置段 JSON 解析失败，按默认值运行：{ex.Message}",
                "ServoPress", category: LogCategory.Config);
            ServoPressStationSection defaults = ServoPressStationSection.CreateDefault();
            ApplySectionRuntime(defaults);
            return defaults;
        }
        catch (Exception ex)
        {
            AppLogger.Warn(
                $"[{StationName}] 读取工位设置段失败，按默认值运行：{ex.Message}",
                "ServoPress", category: LogCategory.Config);
            ServoPressStationSection defaults = ServoPressStationSection.CreateDefault();
            ApplySectionRuntime(defaults);
            return defaults;
        }
    }

    /// <summary>把设备段中的采样防抖与通讯超时/重试应用到运行时。</summary>
    private void ApplySectionRuntime(ServoPressStationSection section)
    {
        Sampler.SignalDebounceMs = Math.Clamp(section.SignalDebounceMs, 0, 2000);
        Transport?.ApplyTimingOptions(section.ResponseTimeoutMs, section.RetryCount);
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

    /// <summary>序列号变更事件（写入发生在后台轮询线程，订阅方需自行切回 UI 线程）</summary>
    public event EventHandler? SerialNumberChanged;

    /// <summary>
    /// 扫码等待超时(ms)；0 = 不限时（默认）。
    /// 开自动扫码时由扫码路由对齐为枪侧触发超时，未开保持默认值。
    /// </summary>
    public int ScanTimeoutMs { get; set; }

    /// <summary>写入挂起条码（扫码枪服务/UI 手动输入调用，校验状态消费）</summary>
    /// <param name="barcode">条码</param>
    public void SetPendingBarcode(string barcode) => Volatile.Write(ref _pendingBarcode, barcode);

    /// <summary>窥视挂起条码（不消费）</summary>
    public string? PendingBarcode => Volatile.Read(ref _pendingBarcode);

    /// <summary>取走挂起条码（原子清空）</summary>
    public string? TakePendingBarcode() => Interlocked.Exchange(ref _pendingBarcode, null);

    #endregion

    #region 扫码工步宿主（IScanStepHost）

    void IScanStepHost.SetError(string? message) => ErrorMessage = message;

    string? IScanStepHost.ValidateProfileRule(string barcode)
    {
        string rule = !string.IsNullOrWhiteSpace(Profile?.CodeRule)
            ? Profile!.CodeRule
            : RunSettings?.SerialNumberPattern ?? string.Empty;
        bool useRegex = !string.IsNullOrWhiteSpace(Profile?.CodeRule)
            ? Profile!.CodeRuleRegularExpressionEnable
            : true;
        return ScanCodeValidationService.MatchesProfileRule(
            barcode,
            rule,
            useRegex: useRegex,
            StationName,
            ModuleIdValue)
            ? null
            : ScanCodeValidationService.FormatProfileRuleFailure(StationNumber, barcode);
    }

    string IScanStepHost.FormatScanTimeoutMessage()
        => ScanCodeValidationService.FormatScanTimeout(StationNumber, ScanTimeoutMs);

    async Task<ScanStepOutcome> IScanStepHost.OnScanVerifiedAsync(string barcode, CancellationToken cancellationToken)
    {
        // 一条产品一条码：校验通过即记录序列号并进参数下发
        SerialNumber = barcode;
        await FireEventAsync(ServoPressEvents.ScanVerified).ConfigureAwait(false);
        return ScanStepOutcome.Completed;
    }

    async Task IScanStepHost.OnScanRejectedAsync(string reason, ScanRejectKind? kind, bool isTimeout, CancellationToken cancellationToken)
    {
        // 超时与校验拒绝同路径：记错误并回待机
        ErrorMessage = reason;
        await FireEventAsync(ServoPressEvents.ScanInvalid).ConfigureAwait(false);
    }

    #endregion

    #region 状态机引用（事件触发）

    /// <summary>所属状态机实例（工厂构建后注入，状态类借此触发转换事件）</summary>
    internal IStateMachine? Machine { get; private set; }

    /// <summary>绑定状态机实例（工厂调用）</summary>
    /// <param name="machine">状态机</param>
    internal void AttachMachine(IStateMachine machine) => Machine = machine;

    /// <summary>向所属状态机投递触发事件（状态类内部使用）</summary>
    /// <param name="eventName">事件名</param>
    internal Task FireEventAsync(string eventName)
    {
        IStateMachine? machine = Machine;
        return machine is null ? Task.CompletedTask : machine.TriggerEventAsync(eventName);
    }

    #endregion

    #region 新一轮测试准备

    /// <summary>
    /// 准备新一轮采集：重置采样器（步序切片 + 曲线缓冲）并开始捕获。
    /// 由 Download 状态在下发成功、即将进入 Running 时调用。
    /// </summary>
    public void BeginNewRun()
    {
        Sampler.Reset(StationSection.CurvePointLimit);
        Sampler.BeginCapture();
        DownloadProgress = null;
        AbortReason = null;
        LastEvaluation = null;
        TestFinishedAt = null;
    }

    /// <summary>准备新一轮（仅清空采样缓冲，不开始曲线捕获；档案下发完成/等待触发时调用）。</summary>
    public void PrepareNewRun()
    {
        Sampler.Reset(StationSection.CurvePointLimit);
        AbortReason = null;
        LastEvaluation = null;
        TestStartedAt = null;
        TestFinishedAt = null;
        TriggerStatusText = string.Empty;
    }

    /// <summary>标记档案已下发/回读成功。</summary>
    public void MarkProfileDownloaded() => ProfileDownloaded = true;

    /// <summary>
    /// 主页“报警清除”（操作员免权限）：写 F0-00 脉冲；若处于 Completed（如产品 NG 结果驻留），
    /// 同步复位状态机回 Wait 并清条码，便于直接进行下一轮。
    /// </summary>
    public async Task<bool> ClearAlarmFromHomeAsync(CancellationToken cancellationToken = default)
    {
        IServoPressTransport? transport = Transport;
        if (transport is null)
        {
            ErrorMessage = LanguageManager.Instance["SP_Err_PlcNotConnected"];
            return false;
        }

        try
        {
            await ServoPressCommandExecutor.ClearAlarmAsync(transport, StationSection, cancellationToken).ConfigureAwait(false);
            ResetCompletedCycleIfNeeded();
            TriggerStatusText = "已发送报警清除";
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"报警清除失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 主页“复位回原”（操作员免权限）：写 F3-04 脉冲；若处于 Completed，同步复位状态机回 Wait 并清条码。
    /// </summary>
    public async Task<bool> HomeReturnFromHomeAsync(CancellationToken cancellationToken = default)
    {
        IServoPressTransport? transport = Transport;
        if (transport is null)
        {
            ErrorMessage = LanguageManager.Instance["SP_Err_PlcNotConnected"];
            return false;
        }

        try
        {
            await ServoPressCommandExecutor.HomeReturnAsync(transport, StationSection, cancellationToken).ConfigureAwait(false);
            ResetCompletedCycleIfNeeded();
            TriggerStatusText = "已发送复位回原";
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"复位回原失败：{ex.Message}";
            return false;
        }
    }

    private void ResetCompletedCycleIfNeeded()
    {
        if ((Machine?.CurrentState ?? string.Empty) != ServoPressStates.Completed)
        {
            return;
        }

        SerialNumber = null;
        TakePendingBarcode();
        _ = FireEventAsync(ServoPressEvents.Reset);
    }

    /// <summary>本轮结束收尾：封存最后一步并停止捕获（Running 退出时调用，幂等）</summary>
    public void EndRun() => Sampler.EndCapture();

    /// <summary>强制丢弃变更检测缓存（换 PLC / 现场手改后需要全量重发）</summary>
    public void InvalidateParameterCache() => ParameterWriter.ResetCache();

    #endregion

    #region IStationRuntime 实现（面向编排层/扫码/主页的通用面）

    /// <inheritdoc />
    public string ModuleId => ModuleIdValue;

    /// <inheritdoc />
    public IStateMachine StateMachine => Machine!;

    /// <inheritdoc />
    public bool IsIdle => (Machine?.CurrentState ?? string.Empty) == ServoPressStates.Wait;

    /// <inheritdoc />
    public bool IsTesting
    {
        get
        {
            string state = Machine?.CurrentState ?? string.Empty;
            return state is ServoPressStates.Download or ServoPressStates.Running;
        }
    }

    /// <inheritdoc />
    public RuntimePhase GetPhase(string stateName) => stateName switch
    {
        ServoPressStates.Wait => RuntimePhase.Idle,
        ServoPressStates.ScanCheck => RuntimePhase.BarcodeCheck,
        ServoPressStates.Download or ServoPressStates.Running => RuntimePhase.RunForward,
        ServoPressStates.Completed => RuntimePhase.Completed,
        _ => RuntimePhase.Other,
    };

    /// <inheritdoc />
    public Task StartFromIdleAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(ServoPressEvents.Start);

    /// <inheritdoc />
    /// <remarks>
    /// 阶段联动：ScanCheck 驻留轮询消费挂起条码，新码写入即覆盖旧码；
    /// Download/Running（机构已动）与 Completed（结果驻留）属锁窗，手动覆盖被拒。
    /// </remarks>
    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        if (IsInLockWindow(state))
        {
            return Task.CompletedTask;
        }

        SetPendingBarcode(barcode);
        return state == ServoPressStates.Wait
            ? FireEventAsync(ServoPressEvents.Start)
            : Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 锁窗（Download/Running：机构已动）不清空不打断；
    /// ScanCheck（校验等待窗口）与 Completed（结果驻留）清码即复位回待机；Wait 仅清理输入面。
    /// </remarks>
    public async Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    {
        string state = Machine?.CurrentState ?? string.Empty;
        if (IsInLockWindow(state))
        {
            return;
        }

        TakePendingBarcode();
        SerialNumber = null;

        if (state is ServoPressStates.ScanCheck or ServoPressStates.Completed)
        {
            await FireEventAsync(ServoPressEvents.Reset).ConfigureAwait(false);
        }
    }

    /// <summary>当前状态是否处于锁窗（禁止设置/覆盖新序列号）：Download/Running/Completed</summary>
    private static bool IsInLockWindow(string state) =>
        state is ServoPressStates.Download or ServoPressStates.Running or ServoPressStates.Completed;

    /// <inheritdoc />
    public string StationCode => SerialNumber ?? string.Empty;

    /// <inheritdoc />
    public string CurrentStateDisplayName => LocalizeState(Machine?.CurrentState ?? string.Empty);

    /// <inheritdoc />
    public event EventHandler? ResultUpdated;

    /// <inheritdoc />
    public event EventHandler<StationErrorEventArgs>? ErrorReported;

    /// <inheritdoc />
    /// <remarks>压机运行报错由主页 VM 订阅 ErrorReported 落右下角粘滞卡片（与电容/绝缘/内阻模块同口径），
    /// 组合根不再桥接居中阻塞弹窗——否则同一条报错居中、右下角各弹一次，功能重复。</remarks>
    public bool UsesInAppErrorNotification => true;

    /// <inheritdoc />
    public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves()
    {
        (double[] x, double[] y) = Sampler.GetCurveSnapshot();
        return x.Length == 0
            ? []
            : [new LiveCurveSnapshot(CurveKey, CurveColorHex, CurveLabelKey, x, y)];
    }

    /// <inheritdoc />
    public bool IsScanAwaitingState(string stateName) => stateName == ServoPressStates.ScanCheck;

    /// <inheritdoc />
    public Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        // 本模块未声明「扫码完成」PLC 信号（参数表无对应地址）：抢占广播降级为本地标记，
        // 领取逻辑仍经 IPreemptiveClaimSource 生效，只是不写 PLC 标志。
        _preemptiveArmed = true;
        AppLogger.Debug($"[{StationName}] 抢占式扫码广播（本地标记，无 PLC 扫码标志）", "ServoPress", category: LogCategory.Test);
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

    /// <summary>当前挂载的抢占领取来源（无 PLC 扫码标志，仅本地语义）</summary>
    internal IPreemptiveClaimSource? PreemptiveClaimSource => _preemptiveClaimSource;

    /// <summary>抢占待领取标记（单测/调试用）</summary>
    internal bool IsPreemptiveArmed => _preemptiveArmed;

    /// <summary>清抢占待领取标记（回待机即作废本轮广播）</summary>
    internal void ResetPreemptiveFlags() => _preemptiveArmed = false;

    /// <inheritdoc />
    public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default)
        => FireEventAsync(ServoPressEvents.ScanInvalid);

    /// <inheritdoc />
    public async Task OnStationStartedAsync(CancellationToken cancellationToken)
    {
        // 启动握手：PLC 未连接仅记录（不阻断，主页显示"未连接"，接上后主页会补发参数）
        IPlcClient? plc = _plcClient;
        if (plc is null)
        {
            AppLogger.Warn($"[{StationName}] 启动握手跳过：工位未绑定 PLC", "ServoPress", category: LogCategory.Config);
            return;
        }

        if (!plc.IsConnected)
        {
            AppLogger.Info($"[{StationName}] 启动握手跳过（PLC {plc.Name} 未连接）", "ServoPress", category: LogCategory.Test);
            return;
        }

        await PushRunParametersAsync(cancellationToken).ConfigureAwait(false);
        AppLogger.Info(
            $"[{StationName}] 启动握手完成（档案 {ProfileName} 参数已下发）",
            "ServoPress", category: LogCategory.Test);
    }

    /// <inheritdoc />
    public async Task PollIdleAsync(CancellationToken cancellationToken)
    {
        // 待机/结果驻留期间按 IdlePollIntervalMs 轮询快照，供主页实时压力/错误信息显示（经防抖）；
        // 采样运行态（Download/Running）由状态机独占轮询，这里不抢占总线。
        if (IsTesting)
        {
            return;
        }

        IServoPressTransport? transport = Transport;
        if (transport is null || !transport.IsConnected)
        {
            return;
        }

        int intervalMs = Math.Clamp(StationSection.IdlePollIntervalMs, 50, 2000);
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastIdlePollTimestamp) < intervalMs)
        {
            return;
        }
        if (Interlocked.CompareExchange(ref _idlePollBusy, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (now - Volatile.Read(ref _lastIdlePollTimestamp) < intervalMs)
            {
                return;
            }
            Volatile.Write(ref _lastIdlePollTimestamp, now);
            await Sampler.PollSnapshotAsync(transport, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"[{StationName}] 待机轮询失败：{ex.Message}", "ServoPress", category: LogCategory.Device);
        }
        finally
        {
            Volatile.Write(ref _idlePollBusy, 0);
        }
    }

    /// <inheritdoc />
    public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
    {
        // 档案/设备段变更后由主页调用：刷新设置段并强制全量重发（换档案可能换了步序与参数）
        ReloadStationSection();
        InvalidateParameterCache();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void RebindCollector(StationCollectorBinding binding)
    {
        // 伺服压机不使用采集器通道（Capabilities 声明无采集器），热重载重绑为空操作
    }

    /// <inheritdoc />
    public void RebindPlc(IPlcClient plc, int stationNumber)
    {
        ArgumentNullException.ThrowIfNull(plc);

        if (_addressesStationNumber != stationNumber)
        {
            _addressesStationNumber = stationNumber;
            // 单站地址不偏移，仅刷新权限表快照（防表与工位号错配）
            _plcAccessGuard?.UpdateAddressTable(ServoPressPlcAddressTable.Create(stationNumber));
        }

        UpdatePlcClient(plc);
    }

    /// <summary>状态机状态名本地化（模块负责，主页仅消费 <see cref="CurrentStateDisplayName"/>）</summary>
    private static string LocalizeState(string state) => state switch
    {
        ServoPressStates.Wait => LanguageManager.Instance["SP_State_Wait"],
        ServoPressStates.ScanCheck => LanguageManager.Instance["SP_State_ScanCheck"],
        ServoPressStates.Download => LanguageManager.Instance["SP_State_Download"],
        ServoPressStates.Running => LanguageManager.Instance["SP_State_Running"],
        ServoPressStates.Completed => LanguageManager.Instance["SP_State_Completed"],
        _ => state,
    };

    #endregion
}
