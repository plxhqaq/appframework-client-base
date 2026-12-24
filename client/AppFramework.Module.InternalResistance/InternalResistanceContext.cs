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
using AppFramework.Module.InternalResistance.Instrument;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;
using AppFramework.Module.InternalResistance.Testing;
using AppFramework.Module.Integration;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.InternalResistance;

/// <summary>ECG内阻测试工位上下文（每个平台工位独立一份，PLC 地址块按 PLC 工位号映射写死）。</summary>
public sealed partial class InternalResistanceContext : IStationRuntime
{
    /// <summary>本上下文所属测试模块 ID（运行时抽象与档案分区的归属键）</summary>
    public const string ModuleIdValue = "EcgInternalResistance";

    private readonly IHardwareRegistry? _hardwareRegistry;
    private readonly object _pendingLock = new();
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly SemaphoreSlim _profileApplyGate = new(1, 1);
    private readonly List<string> _pendingRuns = [];
    private readonly Dictionary<string, string> _barcodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _awaitingReset = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlcAcknowledgement> _acknowledged = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _pollBackoff = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;
    private static readonly TimeSpan PollBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CleanupIoTimeout = TimeSpan.FromSeconds(2);

    private IPlcClient? _plc;
    private int _plcStationNumber;
    private IPlcWordAccess? _testWordAccess;
    private IInstrumentDevice? _instrument;
    private DateTime _lastResolveAttempt = DateTime.MinValue;
    private string? _appliedProfileSignature;
    private IInstrumentDevice? _appliedProfileInstrument;
    private bool _instrumentWasOnline;
    private DateTime _lastProfileApplyAttempt = DateTime.MinValue;
    private string? _lastPollError;

    private string? _pendingBarcode;
    private string? _serialNumber;
    private string? _errorMessage;
    private GraphExecutionResult? _currentResult;

    /// <param name="stationNumber">工位号（从 1 开始）</param>
    /// <param name="stationName">工位名称（状态机名称）</param>
    /// <param name="profileName">测试档案名称</param>
    /// <param name="instrumentName">工位绑定的仪器实例名（空 = 未绑定，解析时回退 TH2518A-30）</param>
    /// <param name="plcName">工位绑定的 PLC 客户端逻辑名（空 = 无 PLC）</param>
    /// <param name="moduleSectionJson">工位段原文（null/空/损坏均回退默认子站配置）</param>
    /// <param name="hardwareRegistry">硬件注册表（解析 PLC 与仪器）</param>
    /// <param name="clock">轮询退避测试时钟</param>
    public InternalResistanceContext(
        int stationNumber,
        string stationName,
        string? profileName,
        string? instrumentName,
        string? plcName,
        string? moduleSectionJson,
        IHardwareRegistry hardwareRegistry,
        Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _hardwareRegistry = hardwareRegistry ?? throw new ArgumentNullException(nameof(hardwareRegistry));
        StationNumber = stationNumber;
        _plcStationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName ?? string.Empty;
        InstrumentName = instrumentName ?? string.Empty;
        PlcName = plcName ?? string.Empty;
        StationSettings = InternalResistanceStationSectionSerializer.Parse(moduleSectionJson);
    }

    /// <summary>测试接缝：直接注入整字访问，不解析硬件注册表。</summary>
    internal InternalResistanceContext(
        int stationNumber,
        string stationName,
        string? profileName,
        string? instrumentName,
        string? plcName,
        InternalResistanceStationSection stationSection,
        IPlcWordAccess testWordAccess,
        Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        StationNumber = stationNumber;
        _plcStationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName ?? string.Empty;
        InstrumentName = instrumentName ?? string.Empty;
        PlcName = plcName ?? string.Empty;
        StationSettings = stationSection;
        _testWordAccess = testWordAccess;
    }

    /// <summary>工位号（从 1 开始）</summary>
    public int StationNumber { get; }
    public int PlcStationNumber => _plcStationNumber;

    /// <summary>工位名称（与状态机同名）</summary>
    public string StationName { get; }

    /// <summary>当前测试档案名称（工位页面可切换）</summary>
    public string ProfileName { get; set; }

    /// <summary>工位绑定的仪器实例名（空 = 未绑定，解析时回退首台 TH2518A-30）</summary>
    public string InstrumentName { get; }

    /// <summary>工位绑定的 PLC 客户端逻辑名（空 = 无 PLC 工位）</summary>
    public string PlcName { get; }

    /// <summary>工位段（条码长度/子站显示名）</summary>
    public InternalResistanceStationSection StationSettings { get; }

    /// <summary>当前测试档案（工厂创建时加载）</summary>
    public TestProfile? Profile { get; set; }

    /// <summary>子站执行器（工厂注入；直接构造时可为 null）</summary>
    public InternalResistanceSubStationRunner? Runner { get; init; }

    public PreTestValidationPipeline? PreTestValidation { get; init; }

    /// <summary>重测限制闸口（组合根注入；null = 未接入，开工前不做重测限制判定）</summary>
    public IRetestLimitGate? RetestLimitGate { get; init; }

    /// <summary>所属状态机实例（工厂构建后注入）</summary>
    public IStateMachine? Machine { get; private set; }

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

    /// <summary>错误信息（仪器不可用/条码为空/PLC 读写失败等）</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        set => _errorMessage = value;
    }

    /// <summary>本次测试开始时间（未开始为 null）</summary>
    public DateTime? TestStartedAt { get; set; }

    /// <summary>本次测试完成时间（未完成时为 null）</summary>
    public DateTime? TestFinishedAt { get; set; }

    /// <summary>当前档案的内腔电阻模块段（无段/未注册时为 null）</summary>
    public InternalResistanceProfileSection? RunSettings => Profile?.ModuleSection as InternalResistanceProfileSection;

    /// <summary>扫码等待超时(ms)；0 = 不限时（本模块无扫码等待态，仅满足接口语义）</summary>
    public int ScanTimeoutMs { get; set; }

    /// <summary>数据链执行结果；写入时触发 <see cref="ResultUpdated"/></summary>
    public GraphExecutionResult? CurrentResult
    {
        get => _currentResult;
        set
        {
            _currentResult = value;
            ResultUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public event EventHandler? ResultUpdated;

    /// <inheritdoc />
    public event EventHandler? SerialNumberChanged;

    /// <inheritdoc />
    public event EventHandler<StationErrorEventArgs>? ErrorReported;

    /// <summary>子站完成事件（工位主页据此逐条落库/上传）</summary>
    public event EventHandler<InternalResistanceSubStationCompletedEventArgs>? SubStationCompleted;

    /// <summary>注入所属状态机（工厂构建后调用）。</summary>
    public void AttachMachine(IStateMachine machine) => Machine = machine;

    /// <summary>向所属状态机投递触发事件（无状态机时为空操作）。</summary>
    public Task FireEventAsync(string eventName, CancellationToken cancellationToken = default)
        => Machine is null ? Task.CompletedTask : Machine.TriggerEventAsync(eventName, cancellationToken);

    /// <summary>取当前档案段；缺失时回退默认段（限值/超时取默认值）。</summary>
    public InternalResistanceProfileSection ResolveRunSettings()
        => RunSettings ?? new InternalResistanceProfileSection();

    /// <summary>按工位绑定名解析仪器；未绑定或未命中回退首台 TH2518A-30。</summary>
    public IInstrumentDevice? ResolveInstrument()
    {
        EnsureDevices();
        return _instrument;
    }

    /// <summary>
    /// 把当前档案设置一次性写入在线仪表（档案选择与离线→在线切换时触发）。
    /// 上下限仅比较器启用时随通道写入；其余内容为触发源/比较器/扫描模式及通道开关。
    /// </summary>
    public async Task<bool> ApplySelectedProfileAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        await _profileApplyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            InternalResistanceProfileSection? profile = RunSettings;
            IInstrumentDevice? instrument = ResolveInstrument();
            if (profile is null || instrument is null || instrument.State != HardwareConnectionState.Connected)
            {
                _instrumentWasOnline = false;
                _appliedProfileInstrument = null;
                _appliedProfileSignature = null;
                return false;
            }

            string signature = InternalResistanceSubStationRunner.BuildProfileSignature(profile);
            if (!force
                && string.Equals(_appliedProfileSignature, signature, StringComparison.Ordinal)
                && ReferenceEquals(_appliedProfileInstrument, instrument))
            {
                _instrumentWasOnline = true;
                return true;
            }

            try
            {
                InternalResistanceSubStationRunner runner = Runner
                    ?? new InternalResistanceSubStationRunner(InstrumentCommandCoordinator.Shared);
                await runner.ApplyProfileAsync(
                    profile,
                    new InstrumentCommandAdapter(instrument),
                    cancellationToken,
                    instrument).ConfigureAwait(false);
                _appliedProfileSignature = signature;
                _appliedProfileInstrument = instrument;
                _instrumentWasOnline = true;
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _appliedProfileSignature = null;
                _appliedProfileInstrument = null;
                AppLogger.Warn($"[{StationName}] 档案设置写入仪表失败：{ex.Message}",
                    "InternalResistance", category: LogCategory.Device);
                return false;
            }
        }
        finally
        {
            _profileApplyGate.Release();
        }
    }

    private async Task SyncProfileToInstrumentAsync(CancellationToken cancellationToken)
    {
        IInstrumentDevice? instrument = ResolveInstrument();
        bool online = instrument is not null && instrument.State == HardwareConnectionState.Connected;
        if (!online)
        {
            _instrumentWasOnline = false;
            _appliedProfileInstrument = null;
            _appliedProfileSignature = null;
            return;
        }

        InternalResistanceProfileSection? profile = RunSettings;
        if (profile is null)
        {
            _instrumentWasOnline = true;
            return;
        }

        string signature = InternalResistanceSubStationRunner.BuildProfileSignature(profile);
        bool onlineEdge = !_instrumentWasOnline || !ReferenceEquals(instrument, _appliedProfileInstrument);
        bool profileChanged = !string.Equals(signature, _appliedProfileSignature, StringComparison.Ordinal);
        if (!onlineEdge && !profileChanged)
        {
            _instrumentWasOnline = true;
            return;
        }

        DateTime now = _clock().UtcDateTime;
        if ((now - _lastProfileApplyAttempt).TotalMilliseconds < 1000)
        {
            return;
        }
        _lastProfileApplyAttempt = now;
        await ApplySelectedProfileAsync(force: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>按工位绑定名解析 PLC 客户端（无 PLC 工位为 null）。</summary>
    public IPlcClient? ResolvePlc()
    {
        EnsureDevices();
        return _plc;
    }

    /// <summary>供状态/轮询读写握手的整字访问（测试接缝注入或 PLC 客户端适配）。</summary>
    private IPlcWordAccess? WordAccess
    {
        get
        {
            EnsureDevices();
            return _testWordAccess;
        }
    }

    /// <summary>供状态写 PLC 的整字访问（无 PLC 时为 null）。</summary>
    public IPlcWordAccess? ResolveWordAccess() => WordAccess;

    /// <summary>
    /// 解析 PLC 与仪器：两者互不阻塞，缺哪台重试哪台（同一次调用最多 1s 一次，
    /// 避免待机轮询每 100ms 打一次注册表）。
    /// </summary>
    private void EnsureDevices()
    {
        if (_hardwareRegistry is null)
        {
            return;
        }

        // PLC 绑定每次都对齐：硬件热重载会 Dispose 旧实例并注册新实例，
        // 只在首次解析时缓存会让工位继续读写已释放的客户端。
        bool plcReplaced = false;
        if (PlcName.Length > 0)
        {
            IPlcClient? bound = _hardwareRegistry.Get(HardwareCategory.Plc, PlcName) as IPlcClient;
            if (!ReferenceEquals(bound, _plc))
            {
                _plc = bound;
                _testWordAccess = bound is null ? null : new PlcClientWordAccess(bound);
                lock (_pendingLock) _pollBackoff.Clear();
                // 地址权限表按实际绑定的 PLC 类型生成地址串（基恩士 DM / Modbus 数字）。
                InternalResistancePlcAddressTables.Publish(StationNumber, _plcStationNumber, StationSettings, bound?.TypeId);
                plcReplaced = true;
            }
        }

        bool instrumentReplaced = RefreshInstrumentBinding();
        if (_testWordAccess is not null && _instrument is not null && !plcReplaced && !instrumentReplaced)
        {
            return;
        }

        DateTime now = _clock().UtcDateTime;
        if (!instrumentReplaced && (now - _lastResolveAttempt).TotalSeconds < 1)
        {
            return;
        }
        _lastResolveAttempt = now;

        if (_instrument is null || instrumentReplaced)
        {
            _instrument = InstrumentDeviceResolver.Resolve(
                _hardwareRegistry, InstrumentName, HardwareDeviceTypes.TH2518A30);
        }
    }

    /// <summary>
    /// 按工位绑定名对齐当前仪表实例：硬件热重载或重新连接可能替换注册表实例，
    /// 只在首次解析时缓存会让调试页/测试一直持有已断开或已释放的旧仪表。
    /// </summary>
    private bool RefreshInstrumentBinding()
    {
        if (InstrumentName.Length > 0)
        {
            IInstrumentDevice? bound = _hardwareRegistry!.Get(HardwareCategory.Instrument, InstrumentName) as IInstrumentDevice;
            if (bound is not null
                && string.Equals(bound.TypeId, HardwareDeviceTypes.TH2518A30, StringComparison.OrdinalIgnoreCase)
                && !ReferenceEquals(bound, _instrument))
            {
                return true;
            }
        }
        return _instrument is not null
            && !ReferenceEquals(_hardwareRegistry!.Get(HardwareCategory.Instrument, _instrument.Name), _instrument);
    }

    /// <summary>
    /// 待机轮询（编排层约每 100ms 调用一次）：读各启用子站握手 → 处理复位/启动请求 →
    /// 条码入队后触发 Start。本方法只入队不跑测试，也不阻塞调用方（同一时刻只有一轮在跑）。
    /// </summary>
    public async Task PollIdleAsync(CancellationToken cancellationToken = default)
    {
        if (!await _pollGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            ReportPollErrorOnce("上一轮待机轮询尚未结束，本轮跳过");
            return;
        }

        try
        {
            IPlcWordAccess? plc = WordAccess;
            if (plc is null)
            {
                ReportPollErrorOnce("未解析到 PLC 客户端（检查工位 PLC 绑定）");
                return;
            }
            if (Machine is { } activeMachine
                && !string.Equals(activeMachine.CurrentState, InternalResistanceStates.Wait, StringComparison.Ordinal)
                && !string.IsNullOrEmpty(activeMachine.CurrentState))
            {
                // 测试执行期间仍需响应 PLC 触发握手（触发复位后清零收触发完成位），不启动新测试
                await ReconcileTriggerRepliesAsync(plc, cancellationToken).ConfigureAwait(false);
                return;
            }

            await SyncProfileToInstrumentAsync(cancellationToken).ConfigureAwait(false);
            IReadOnlyList<SectionValidationError> invalid =
            [
                .. InternalResistanceSectionValidator.ValidateProfile(ResolveRunSettings()),
                .. InternalResistanceSectionValidator.ValidateStation(StationSettings, ResolveRunSettings())
            ];
            if (invalid.Count > 0)
            {
                ReportPollErrorOnce("工位配置无效：" + string.Join("; ", invalid.Select(e => e.Key)));
                return;
            }

            await ReconcileAcknowledgementsAsync(plc, cancellationToken).ConfigureAwait(false);
            bool anyQueued = false;
            bool recovered = false;
            foreach (InternalResistanceSubStation sub in StationSettings.SubStations.Where(s => s.Enabled))
            {
                if (_pollBackoff.TryGetValue(sub.Name, out DateTimeOffset retryAt) && _clock() < retryAt)
                {
                    continue;
                }
                lock (_pendingLock)
                {
                    if (_acknowledged.ContainsKey(sub.Name) || _awaitingReset.Contains(sub.Name))
                    {
                        continue;
                    }
                }

                try
                {
                    InternalResistancePlcHandshake handshake = CreateHandshake(plc);
                    InternalResistancePlcSnapshot snapshot = await BoundedAsync(() => handshake.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                    if (!snapshot.IsValidAck)
                    {
                        throw new InvalidOperationException($"子站「{sub.Name}」应答字非法：{snapshot.AckWord}");
                    }

                    await ApplyTriggerReplyAsync(handshake, snapshot, cancellationToken).ConfigureAwait(false);
                    if (snapshot.ResetRequest)
                    {
                        await BoundedAsync(() => handshake.WriteTestCompleteAsync(false, cancellationToken), cancellationToken).ConfigureAwait(false);
                        await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
                        await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                        ForgetAcknowledgement(sub.Name);
                    }
                    else if (!snapshot.StartRequest || snapshot.IsResultReady)
                    {
                        // 触发已复位或上轮结果尚未被取走：只完成收触发完成位握手，不启动新测试
                    }
                    else
                    {
                        string barcode = await handshake.ReadBarcodeAsync(StationSettings.BarcodeLength, cancellationToken)
                            .ConfigureAwait(false);
                        if (barcode.Length == 0)
                        {
                            barcode = TakePendingBarcode() ?? string.Empty;
                            if (barcode.Length == 0 && StationSettings.TimestampFallbackWhenBarcodeEmpty)
                            {
                                barcode = _clock().ToString("yyyyMMddHHmmssfff");
                                AppLogger.Warn($"[{StationName}] 子站「{sub.Name}」PLC 条码为空，使用时间戳条码 {barcode}",
                                    "InternalResistance", category: LogCategory.Test);
                            }
                        }

                        if (Machine is { } currentMachine
                            && !string.Equals(currentMachine.CurrentState, InternalResistanceStates.Wait, StringComparison.Ordinal))
                        {
                            // 状态机已在读条码期间离开 Wait：触发握手已完成，但不再入队
                        }
                        else if (barcode.Length == 0)
                        {
                            lock (_pendingLock) _acknowledged[sub.Name] = NewAcknowledgement(PlcAcknowledgementStage.ResultOwed);
                            await ReconcileSideAsync(plc, sub, cancellationToken).ConfigureAwait(false);
                            ReportError(string.Format(
                                LanguageManager.Instance.TryGet("IR_Err_BarcodeEmpty") ?? "子站「{0}」条码为空，已回写 NG", sub.Name));
                        }
                        else
                        {
                            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                            lock (_pendingLock)
                            {
                                _acknowledged[sub.Name] = NewAcknowledgement(PlcAcknowledgementStage.Testing);
                                _barcodes[sub.Name] = barcode;
                                if (!_pendingRuns.Contains(sub.Name)) _pendingRuns.Add(sub.Name);
                            }
                            anyQueued = true;
                            AppLogger.Info($"[{StationName}] 子站「{sub.Name}」收到启动请求：条码 {barcode}",
                                "InternalResistance", category: LogCategory.Test);
                        }
                    }

                    lock (_pendingLock) _pollBackoff.Remove(sub.Name);
                    recovered = true;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    bool acceptedReconciliation;
                    lock (_pendingLock)
                    {
                        acceptedReconciliation = _acknowledged.ContainsKey(sub.Name);
                        if (!acceptedReconciliation)
                        {
                            _pollBackoff[sub.Name] = _clock() + PollBackoff;
                        }
                    }
                    ReportPollErrorOnce($"处理子站「{sub.Name}」握手失败：{ex.Message}");
                }
            }

            if (recovered) _lastPollError = null;
            if (anyQueued) await FireEventAsync(InternalResistanceEvents.Start, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pollGate.Release();
        }
    }

    /// <summary>
    /// 执行期间只做触发握手：PLC 触发 1 → 收触发完成写 1；触发复位 0 → 收触发完成写 0。
    /// </summary>
    private async Task ReconcileTriggerRepliesAsync(IPlcWordAccess plc, CancellationToken cancellationToken)
    {
        foreach (InternalResistanceSubStation sub in StationSettings.SubStations.Where(s => s.Enabled))
        {
            if (_pollBackoff.TryGetValue(sub.Name, out DateTimeOffset retryAt) && _clock() < retryAt)
            {
                continue;
            }
            try
            {
                InternalResistancePlcHandshake handshake = CreateHandshake(plc);
                InternalResistancePlcSnapshot snapshot = await BoundedAsync(
                    () => handshake.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                await ApplyTriggerReplyAsync(handshake, snapshot, cancellationToken).ConfigureAwait(false);
                lock (_pendingLock) _pollBackoff.Remove(sub.Name);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lock (_pendingLock) _pollBackoff[sub.Name] = _clock() + PollBackoff;
                ReportPollErrorOnce($"处理子站「{sub.Name}」触发握手失败：{ex.Message}");
            }
        }
    }

    private async Task ApplyTriggerReplyAsync(
        InternalResistancePlcHandshake handshake,
        InternalResistancePlcSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        if (snapshot.StartRequest == snapshot.TriggerReply)
        {
            return;
        }
        bool reply = snapshot.StartRequest;
        await BoundedAsync(() => handshake.WriteTriggerReplyAsync(reply, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task ReconcileAcknowledgementsAsync(IPlcWordAccess plc, CancellationToken cancellationToken)
    {
        string[] sides;
        lock (_pendingLock) sides = [.. _acknowledged.Keys];
        foreach (string side in sides)
        {
            InternalResistanceSubStation? sub = StationSettings.SubStations.FirstOrDefault(s => s.Name == side && s.Enabled);
            if (sub is null) continue;
            lock (_pendingLock)
            {
                if (_pollBackoff.TryGetValue(side, out DateTimeOffset retryAt) && _clock() < retryAt)
                {
                    continue;
                }
            }
            try
            {
                await ReconcileSideAsync(plc, sub, cancellationToken).ConfigureAwait(false);
                lock (_pendingLock) _pollBackoff.Remove(sub.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lock (_pendingLock) _pollBackoff[sub.Name] = _clock() + PollBackoff;
                ReportPollErrorOnce($"子站「{sub.Name}」PLC 握手恢复失败：{ex.Message}");
            }
        }
    }

    private async Task ReconcileSideAsync(IPlcWordAccess plc, InternalResistanceSubStation sub, CancellationToken cancellationToken,
        bool abort = false)
    {
        InternalResistancePlcHandshake handshake = CreateHandshake(plc);
        InternalResistancePlcSnapshot snapshot = await BoundedAsync(() => handshake.ReadAsync(cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        if (!snapshot.IsValidAck) throw new InvalidOperationException($"子站「{sub.Name}」应答字非法：{snapshot.AckWord}");
        await ApplyTriggerReplyAsync(handshake, snapshot, cancellationToken).ConfigureAwait(false);
        PlcAcknowledgementStage stage = default;
        DateTimeOffset since = default;
        lock (_pendingLock)
        {
            if (!_acknowledged.TryGetValue(sub.Name, out PlcAcknowledgement? acknowledgement)) return;
            stage = acknowledgement.Stage;
            since = acknowledgement.Since;
        }

        if (snapshot.ResetRequest)
        {
            await BoundedAsync(() => handshake.WriteTestCompleteAsync(false, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            ForgetAcknowledgement(sub.Name);
            return;
        }
        if (stage == PlcAcknowledgementStage.ResultOwed || (abort && stage == PlcAcknowledgementStage.Testing))
        {
            await BoundedAsync(() => handshake.WriteResultAsync(InternalResistanceAddressTable.ResultNg, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteTestCompleteAsync(true, cancellationToken), cancellationToken).ConfigureAwait(false);
            lock (_pendingLock) _acknowledged[sub.Name] = NewAcknowledgement(PlcAcknowledgementStage.AwaitingReset);
            return;
        }
        if (stage == PlcAcknowledgementStage.ResultWritten)
        {
            await BoundedAsync(() => handshake.WriteTestCompleteAsync(true, cancellationToken), cancellationToken).ConfigureAwait(false);
            lock (_pendingLock) _acknowledged[sub.Name] = NewAcknowledgement(PlcAcknowledgementStage.AwaitingReset);
            return;
        }
        if (stage == PlcAcknowledgementStage.AwaitingReset && _clock() - since >= ResultReceivedTimeout)
        {
            await ReleaseAwaitingResetAsync(handshake, sub).ConfigureAwait(false);
            ForgetAcknowledgement(sub.Name);
        }
    }

    internal InternalResistancePlcHandshake CreateHandshake(IPlcWordAccess plc)
    {
        InternalResistancePlcStationConfig config = InternalResistancePlcStationMap.Resolve(_plcStationNumber);
        int barcodeWord = PlcAddressFormat.TryParseWordAddress(StationSettings.SerialNumberStartAddress, out int custom)
            ? custom
            : config.BarcodeWord;
        return new InternalResistancePlcHandshake(plc, config with { BarcodeWord = barcodeWord });
    }

    private TimeSpan ResultReceivedTimeout
        => TimeSpan.FromMilliseconds(Math.Clamp(StationSettings.ResultReceivedTimeoutMs, 100, 60000));

    private async Task ReleaseAwaitingResetAsync(InternalResistancePlcHandshake handshake, InternalResistanceSubStation sub)
    {
        AppLogger.Warn(
            $"[{StationName}] 子站「{sub.Name}」等待收结果完成信号超时（{ResultReceivedTimeout.TotalMilliseconds:0}ms），跳过等待并继续后续流程",
            "InternalResistance",
            category: LogCategory.Test);
        try
        {
            await BoundedAsync(() => handshake.WriteTestCompleteAsync(false, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteResultAsync(0, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            await BoundedAsync(() => handshake.ClearValidationFailAsync(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.Warn(
                $"[{StationName}] 子站「{sub.Name}」超时后清理 PLC 握手位失败：{ex.Message}",
                "InternalResistance",
                category: LogCategory.Test);
        }
    }

    internal Task ReconcilePlcAcknowledgementsAsync()
        => ReconcileWithCleanupTokenAsync();

    private async Task ReconcileWithCleanupTokenAsync()
    {
        IPlcWordAccess? plc = WordAccess;
        if (plc is null) return;
        string[] sides;
        lock (_pendingLock) sides = [.. _acknowledged.Keys];
        foreach (string side in sides)
        {
            InternalResistanceSubStation? sub = StationSettings.SubStations.FirstOrDefault(s => s.Name == side && s.Enabled);
            if (sub is null) continue;
            try
            {
                await ReconcileSideAsync(plc, sub, CancellationToken.None, abort: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReportPollErrorOnce($"子站「{sub.Name}」PLC 握手清理失败：{ex.Message}");
            }
        }
    }

    private static async Task BoundedAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CleanupIoTimeout);
        try
        {
            await operation().WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 超时必须表现为 TimeoutException：若按取消异常外抛，StandbyPollMonitor 会当作停止信号
            // 退出整个待机轮询循环，等于一次 PLC 读超时就让全部工位停止轮询。
            throw new TimeoutException($"PLC 写操作超过 {CleanupIoTimeout.TotalSeconds:0.#}s 未完成");
        }
    }

    private static async Task<T> BoundedAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CleanupIoTimeout);
        try
        {
            return await operation().WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"PLC 读操作超过 {CleanupIoTimeout.TotalSeconds:0.#}s 未完成");
        }
    }

    private void ForgetQueuedAcknowledgements()
    {
        lock (_pendingLock)
        {
            foreach (string side in _acknowledged
                .Where(pair => pair.Value.Stage == PlcAcknowledgementStage.Testing)
                .Select(pair => pair.Key)
                .ToArray())
            {
                _acknowledged.Remove(side);
                _pollBackoff.Remove(side);
            }
        }
    }

    private void ForgetAcknowledgement(string sideName)
    {
        lock (_pendingLock)
        {
            _acknowledged.Remove(sideName);
            _awaitingReset.Remove(sideName);
            _barcodes.Remove(sideName);
            _pendingRuns.Remove(sideName);
            _pollBackoff.Remove(sideName);
        }
    }

    internal bool HasPlcAcknowledgement(string sideName)
    {
        lock (_pendingLock) return _acknowledged.ContainsKey(sideName);
    }

    internal void MarkPlcResultWritten(string sideName)
    {
        lock (_pendingLock)
        {
            if (_acknowledged.ContainsKey(sideName)) _acknowledged[sideName] = NewAcknowledgement(PlcAcknowledgementStage.ResultWritten);
        }
    }

    private PlcAcknowledgement NewAcknowledgement(PlcAcknowledgementStage stage)
        => new(stage, _clock());

    private enum PlcAcknowledgementStage { Testing, ResultOwed, ResultWritten, AwaitingReset }

    private sealed record PlcAcknowledgement(PlcAcknowledgementStage Stage, DateTimeOffset Since);

    /// <summary>取走待测子站队列（状态机消费；取走即清空）。</summary>
    internal IReadOnlyList<string> TakePendingRuns()
    {
        lock (_pendingLock)
        {
            IReadOnlyList<string> runs = [.. _pendingRuns];
            _pendingRuns.Clear();
            return runs;
        }
    }

    /// <summary>取指定子站最近一次启动请求携带的条码（无则空串）。</summary>
    internal string GetBarcode(string sideName)
    {
        lock (_pendingLock)
        {
            return _barcodes.GetValueOrDefault(sideName, string.Empty);
        }
    }

    /// <summary>结果已回写 PLC：该子站转入等复位态，后续启动请求在复位前被忽略。</summary>
    internal void MarkResultWritten(string sideName)
    {
        lock (_pendingLock)
        {
            _awaitingReset.Add(sideName);
            if (_acknowledged.ContainsKey(sideName)) _acknowledged[sideName] = NewAcknowledgement(PlcAcknowledgementStage.AwaitingReset);
            _pendingRuns.Remove(sideName);
        }
    }

    /// <summary>清空待测队列与各子站条码（复位/回待机时作废尚未启动的残留，避免下一轮跑旧条码）。</summary>
    internal void ClearPendingRuns()
    {
        lock (_pendingLock)
        {
            _pendingRuns.Clear();
            _barcodes.Clear();
        }
    }

    /// <summary>发布子站完成事件（逐条落库/上传）。</summary>
    public void PublishSubStationCompleted(InternalResistanceSubStationCompletedEventArgs args)
        => SubStationCompleted?.Invoke(this, args);

    /// <summary>写入本轮结果并触发 <see cref="ResultUpdated"/>。</summary>
    public void SetCurrentResult(GraphExecutionResult result) => CurrentResult = result;

    /// <summary>上报错误（记录并触发 <see cref="ErrorReported"/>）。</summary>
    public void ReportError(string message)
    {
        _errorMessage = message;
        ErrorReported?.Invoke(this, new StationErrorEventArgs(StationName, StationNumber, message, requiresUnlock: true));
    }

    private void ReportPollErrorOnce(string message)
    {
        if (string.Equals(_lastPollError, message, StringComparison.Ordinal))
        {
            return;
        }
        _lastPollError = message;
        AppLogger.Warn($"[{StationName}] {message}", "InternalResistance", category: LogCategory.Device);
    }

    #region 序列号处理（手动输入/扫码路由投递）

    /// <summary>写入挂起条码（UI 手动输入/扫码路由投递）。</summary>
    public void SetPendingBarcode(string barcode)
        => Volatile.Write(ref _pendingBarcode, barcode);

    /// <summary>窥视挂起条码（不消费）。</summary>
    internal string? PendingBarcode => Volatile.Read(ref _pendingBarcode);

    /// <summary>取走挂起条码（原子清空）。</summary>
    internal string? TakePendingBarcode()
        => Interlocked.Exchange(ref _pendingBarcode, null);

    /// <summary>手动启动：把同一手动条码写入指定子站（无 PLC 台架调试用）。</summary>
    /// <remarks>手动（无 PLC）路径：调用方写完全部启用子站的侧条码后再
    /// <see cref="StartFromIdleAsync"/>，由后者把有条码的启用子站加入待测队列。</remarks>
    public void SetSideBarcodeForManual(string sideName, string barcode)
    {
        lock (_pendingLock)
        {
            _barcodes[sideName] = barcode;
        }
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
    public bool IsIdle => string.Equals(Machine?.CurrentState, InternalResistanceStates.Wait, StringComparison.Ordinal);

    /// <inheritdoc />
    public bool IsTesting => string.Equals(Machine?.CurrentState, InternalResistanceStates.Testing, StringComparison.Ordinal);

    /// <inheritdoc />
    public RuntimePhase GetPhase(string stateName) => stateName switch
    {
        InternalResistanceStates.Wait => RuntimePhase.Idle,
        InternalResistanceStates.Testing => RuntimePhase.RunForward,
        _ => RuntimePhase.Other
    };

    /// <inheritdoc />
    /// <remarks>空闲启动：优先执行 PLC 已入队的请求；无请求时用主页手动条码启动全部启用子站（无 PLC 台架调试）。</remarks>
    public Task StartFromIdleAsync(CancellationToken cancellationToken = default)
    {
        bool hasPlcRequest;
        lock (_pendingLock) hasPlcRequest = _pendingRuns.Count > 0;
        if (!hasPlcRequest)
        {
            string barcode = PendingBarcode?.Trim() ?? string.Empty;
            if (barcode.Length == 0)
            {
                const string message = "未设置手动条码，无法手动启动";
                AppLogger.Warn($"[{StationName}] {message}", "InternalResistance", category: LogCategory.Test);
                throw new InvalidOperationException(message);
            }
            lock (_pendingLock)
            {
                foreach (InternalResistanceSubStation sub in StationSettings.SubStations.Where(s => s.Enabled))
                {
                    _barcodes[sub.Name] = barcode;
                    if (!_pendingRuns.Contains(sub.Name)) _pendingRuns.Add(sub.Name);
                }
            }
        }
        return FireEventAsync(InternalResistanceEvents.Start, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 站级单条码提交不是本模块支持的路径（每个子站有各自条码；手动测试由 UI 写侧条码
    /// ——<c>SetSideBarcodeForManual</c>——后再 <see cref="StartFromIdleAsync"/>）；
    /// 这里只记录挂起条码，不入队也不触发 Start，避免空队列启动弹出解锁错误。
    /// </remarks>
    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        SetPendingBarcode(barcode);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>Testing 属锁窗不清空不打断；Testing 以外清码、作废未启动的残留队列并触发 Reset 回待机。</remarks>
    public Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    {
        TakePendingBarcode();
        ClearPendingRuns();
        if (Machine is not { CurrentState: InternalResistanceStates.Testing })
        {
            ForgetQueuedAcknowledgements();
        }
        SerialNumber = null;
        return FireEventAsync(InternalResistanceEvents.Reset);
    }

    /// <inheritdoc />
    public string StationCode => SerialNumber ?? string.Empty;

    /// <inheritdoc />
    public bool UsesInAppErrorNotification => true;

    /// <inheritdoc />
    public string CurrentStateDisplayName => Machine?.CurrentState == InternalResistanceStates.Testing
        ? LanguageManager.Instance["IR_StateTesting"]
        : LanguageManager.Instance["IR_StateWait"];

    /// <inheritdoc />
    public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves() => [];

    /// <inheritdoc />
    public Task OnStationStartedAsync(CancellationToken cancellationToken)
    {
        // 启动握手：探测 PLC/仪器可用性（测试启动时再次解析），失败只记日志不阻断工位装配
        IPlcClient? plc = ResolvePlc();
        IInstrumentDevice? instrument = ResolveInstrument();
        AppLogger.Info(
            $"[{StationName}] 启动握手：PLC「{plc?.Name ?? "-"}」仪器「{instrument?.Name ?? "-"}」",
            "InternalResistance",
            category: LogCategory.Device);
        _ = ApplySelectedProfileAsync();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IPlcClient? PlcClient => ResolvePlc();

    /// <inheritdoc />
    public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
    {
        // 仪器参数由档案在每轮测试前下发（见测试状态），档案切换无额外参数可推
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void RebindCollector(StationCollectorBinding binding)
    {
        // 本模块不使用采集器通道（Capabilities 声明无采集器），热重载重绑为空操作
    }

    /// <inheritdoc />
    public void RebindPlc(IPlcClient plc, int stationNumber)
    {
        ArgumentNullException.ThrowIfNull(plc);
        _plcStationNumber = stationNumber;
        _plc = plc;
        _testWordAccess = new PlcClientWordAccess(plc);
        _lastResolveAttempt = DateTime.MinValue;
        lock (_pendingLock) _pollBackoff.Clear();
        InternalResistancePlcAddressTables.Publish(StationNumber, _plcStationNumber, StationSettings, plc.TypeId);
    }

    /// <inheritdoc />
    public bool IsScanAwaitingState(string stateName) => false;

    /// <inheritdoc />
    public Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source)
    {
        // 本模块启动请求自带条码（PLC 条码区），不参与抢占领取
    }

    /// <inheritdoc />
    public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    #endregion
}

/// <summary>子站完成事件（工位主页据此逐条落库/上传）。</summary>
public sealed class InternalResistanceSubStationCompletedEventArgs(
    InternalResistanceSubStationResult result,
    GraphExecutionResult graph,
    string subStationName,
    string serialNumber,
    DateTime startedAt,
    DateTime finishedAt) : EventArgs
{
    public InternalResistanceSubStationResult Result { get; } = result;
    public GraphExecutionResult Graph { get; } = graph;
    public string SubStationName { get; } = subStationName;
    public string SerialNumber { get; } = serialNumber;
    public DateTime StartedAt { get; } = startedAt;
    public DateTime FinishedAt { get; } = finishedAt;
}
