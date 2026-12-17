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
using AppFramework.Module.Integration;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Protocol;
using AppFramework.Module.InsulationResistance.Testing;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.InsulationResistance;

/// <summary>独立测试类型的工位运行时；PLC 协议集中在 Protocol，仪表逻辑集中在各 Engine。</summary>
public sealed class InsulationResistanceContext : IStationRuntime
{
    private readonly IHardwareRegistry? _hardwareRegistry;
    private readonly object _pendingLock = new();
    private PlcInternalHeartbeatChannel? _internalHeartbeat;
    private string? _internalHeartbeatKey;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly List<string> _pendingRuns = [];
    private readonly Dictionary<string, string> _barcodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlcAcknowledgement> _acknowledged = new(StringComparer.Ordinal);
    private readonly HashSet<string> _resultReadyBlocked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _pollBackoff = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;
    private static readonly TimeSpan PollBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CleanupIoTimeout = TimeSpan.FromSeconds(2);
    private IPlcClient? _plc;
    private int _plcStationNumber;
    private IPlcWordAccess? _testWordAccess;
    private IInstrumentDevice? _instrument;
    private DateTime _lastResolveAttempt = DateTime.MinValue;
    private string? _deviceResolutionError;
    private string? _safetyFault;
    private string? _lastPollError;
    private string? _pendingBarcode;
    private string? _serialNumber;
    private GraphExecutionResult? _currentResult;

    public InsulationResistanceContext(InsulationResistanceDefinition definition, int stationNumber, string stationName,
        string? profileName, string? instrumentName, string? plcName, string? moduleSectionJson,
        IHardwareRegistry hardwareRegistry, Func<DateTimeOffset>? clock = null)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _hardwareRegistry = hardwareRegistry ?? throw new ArgumentNullException(nameof(hardwareRegistry));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        StationNumber = stationNumber;
        _plcStationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName ?? string.Empty;
        InstrumentName = instrumentName ?? string.Empty;
        PlcName = plcName ?? string.Empty;
        StationSettings = InsulationResistanceStationSectionSerializer.Parse(moduleSectionJson);
    }

    internal InsulationResistanceContext(InsulationResistanceDefinition definition, int stationNumber, string stationName,
        InsulationResistanceStationSection stationSection, IPlcWordAccess wordAccess,
        Func<DateTimeOffset>? clock = null, IInstrumentDevice? instrument = null)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        StationNumber = stationNumber;
        _plcStationNumber = stationNumber;
        StationName = stationName;
        ProfileName = string.Empty;
        InstrumentName = string.Empty;
        PlcName = string.Empty;
        StationSettings = stationSection;
        _testWordAccess = wordAccess;
        _instrument = instrument;
    }

    public InsulationResistanceDefinition Definition { get; }
    public int StationNumber { get; }
    public int PlcStationNumber => _plcStationNumber;
    public int PlcAddressStart => InsulationResistancePlcStationMap.Resolve(_plcStationNumber).AddressStart;
    public string StationName { get; }
    public string ProfileName { get; set; }
    public string InstrumentName { get; }
    public string PlcName { get; }
    public InsulationResistanceStationSection StationSettings { get; }
    public TestProfile? Profile { get; set; }
    public InsulationResistanceSubStationRunner? Runner { get; init; }
    public IInsulationResistanceEngine? Engine { get; init; }
    public PreTestValidationPipeline? PreTestValidation { get; init; }

    /// <summary>重测限制闸口（组合根注入；null = 未接入，开工前不做重测限制判定）</summary>
    public IRetestLimitGate? RetestLimitGate { get; init; }
    public IStateMachine? Machine { get; private set; }
    public string? ErrorMessage { get; set; }
    public DateTime? TestStartedAt { get; set; }
    public DateTime? TestFinishedAt { get; set; }
    public int ScanTimeoutMs { get; set; }
    public InsulationResistanceProfileSection? RunSettings => Profile?.ModuleSection as InsulationResistanceProfileSection;
    public InsulationResistanceProfileSection ResolveRunSettings() => RunSettings ?? Definition.CreateProfile();
    public string? DeviceResolutionError => _deviceResolutionError;
    public bool IsSafetyFaulted { get { lock (_pendingLock) return _safetyFault is not null; } }
    public string? SafetyFault { get { lock (_pendingLock) return _safetyFault; } }

    internal bool RequiresSafetyConfirmation(InsulationResistanceProfileSection profile)
    {
        if (Engine is null) return false;
        try { return Engine.RequiresSafetyConfirmationFor(profile); }
        catch (InvalidOperationException) { return Engine.RequiresSafetyConfirmation; }
    }

    internal bool LatchesSafetyFault(InsulationResistanceProfileSection profile)
    {
        if (Engine is null) return false;
        try { return Engine.LatchesSafetyFaultFor(profile); }
        catch (InvalidOperationException) { return Engine.LatchesSafetyFault; }
    }

    public void LatchSafetyFault(string message)
    {
        string fault;
        lock (_pendingLock)
        {
            fault = string.IsNullOrWhiteSpace(message) ? "未知安全故障" : message;
            _safetyFault = fault;
        }
        ReportError(fault);
    }

    public void BlockResultReady(string subStationName)
    {
        if (string.IsNullOrWhiteSpace(subStationName)) return;
        lock (_pendingLock) _resultReadyBlocked.Add(subStationName);
    }

    internal bool IsResultReadyBlocked(string subStationName)
    {
        lock (_pendingLock) return _safetyFault is not null || _resultReadyBlocked.Contains(subStationName);
    }

    public async Task<bool> ConfirmSafetyRecoveredAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSafetyFaulted || Runner is null) return false;
        InsulationResistanceProfileSection profile = ResolveRunSettings();
        IInstrumentDevice? instrument = ResolveInstrument();
        if (instrument is null || instrument.State != HardwareConnectionState.Connected) return false;
        if (!await Runner.ResetSafetyFaultAsync(profile, instrument, cancellationToken).ConfigureAwait(false)) return false;
        lock (_pendingLock)
        {
            _safetyFault = null;
            _resultReadyBlocked.Clear();
        }
        return true;
    }

    public string? SerialNumber
    {
        get => _serialNumber;
        set { if (_serialNumber == value) return; _serialNumber = value; SerialNumberChanged?.Invoke(this, EventArgs.Empty); }
    }

    public GraphExecutionResult? CurrentResult
    {
        get => _currentResult;
        set { _currentResult = value; ResultUpdated?.Invoke(this, EventArgs.Empty); }
    }

    public event EventHandler? ResultUpdated;
    public event EventHandler? SerialNumberChanged;
    public event EventHandler<StationErrorEventArgs>? ErrorReported;
    public event EventHandler<InsulationResistanceSubStationCompletedEventArgs>? SubStationCompleted;

    public void AttachMachine(IStateMachine machine) => Machine = machine;
    public Task FireEventAsync(string eventName, CancellationToken cancellationToken = default) =>
        Machine is null ? Task.CompletedTask : Machine.TriggerEventAsync(eventName, cancellationToken);
    public void SetCurrentResult(GraphExecutionResult result) => CurrentResult = result;
    public void PublishSubStationCompleted(InsulationResistanceSubStationCompletedEventArgs args)
    {
        if (SubStationCompleted is not { } handlers) return;
        foreach (EventHandler<InsulationResistanceSubStationCompletedEventArgs> handler in handlers.GetInvocationList()
                     .OfType<EventHandler<InsulationResistanceSubStationCompletedEventArgs>>())
        {
            try { handler(this, args); } catch (Exception ex) { ReportError($"子站结果订阅者失败：{ex.Message}"); }
        }
    }
    public void ReportError(string message)
    {
        ErrorMessage = message;
        ErrorReported?.Invoke(this, new StationErrorEventArgs(StationName, StationNumber, message, requiresUnlock: true));
    }

    public IInstrumentDevice? ResolveInstrument() { EnsureDevices(); return _instrument; }
    public IPlcClient? ResolvePlc() { EnsureDevices(); return _plc; }
    public IPlcWordAccess? ResolveWordAccess() { EnsureDevices(); return _testWordAccess; }

    private void EnsureDevices()
    {
        if (_hardwareRegistry is null) return;
        InsulationResistanceProfileSection profile = ResolveRunSettings();
        if (RequiresSafetyConfirmation(profile))
        {
            EnsureSafetyDevices(profile);
            return;
        }
        string expectedTypeId = HardwareDeviceTypes.TH2690;
        bool instrumentNeedsResolve = _instrument is null
            || !Definition.SupportedInstrumentTypeIds.Contains(_instrument.TypeId, StringComparer.OrdinalIgnoreCase)
            || !string.Equals(_instrument.TypeId, expectedTypeId, StringComparison.OrdinalIgnoreCase);
        bool instrumentReplaced = RefreshInstrumentBinding(expectedTypeId);
        bool plcReplaced = RefreshPlcBinding();
        if (!instrumentNeedsResolve && !instrumentReplaced && !plcReplaced && _testWordAccess is not null) return;
        DateTime now = _clock().UtcDateTime;
        if (!instrumentReplaced && (now - _lastResolveAttempt).TotalSeconds < 1) return;
        _lastResolveAttempt = now;
        if (!instrumentNeedsResolve && !instrumentReplaced) return;
        _deviceResolutionError = null;
        _instrument = InstrumentDeviceResolver.Resolve(_hardwareRegistry, InstrumentName, expectedTypeId);
    }

    /// <summary>
    /// 按工位绑定名对齐当前仪表实例：硬件热重载或重新连接可能替换注册表实例，
    /// 只在首次解析时缓存会让调试页/测试一直持有已断开或已释放的旧仪表。
    /// </summary>
    private bool RefreshInstrumentBinding(string expectedTypeId)
    {
        if (InstrumentName.Length > 0)
        {
            IInstrumentDevice? bound = _hardwareRegistry!.Get(HardwareCategory.Instrument, InstrumentName) as IInstrumentDevice;
            if (bound is not null
                && string.Equals(bound.TypeId, expectedTypeId, StringComparison.OrdinalIgnoreCase)
                && !ReferenceEquals(bound, _instrument))
            {
                return true;
            }
        }
        return _instrument is not null
            && !ReferenceEquals(_hardwareRegistry!.Get(HardwareCategory.Instrument, _instrument.Name), _instrument);
    }

    private void EnsureSafetyDevices(InsulationResistanceProfileSection profile)
    {
        const string expectedTypeId = HardwareDeviceTypes.TH2690;
        bool bindingReplaced = RefreshInstrumentBinding(expectedTypeId);
        bool instrumentReady = _instrument is not null
            && string.Equals(_instrument.TypeId, expectedTypeId, StringComparison.OrdinalIgnoreCase);
        bool plcReplaced = RefreshPlcBinding();
        if (!bindingReplaced && instrumentReady && !plcReplaced && _testWordAccess is not null)
        {
            _deviceResolutionError = null;
            return;
        }
        DateTime now = _clock().UtcDateTime;
        if (!bindingReplaced && (now - _lastResolveAttempt).TotalSeconds < 1) return;
        _lastResolveAttempt = now;
        ResolveSafetyInstrument(expectedTypeId);
    }

    /// <summary>
    /// 按工位绑定名对齐当前 PLC 客户端实例。硬件热重载会 Dispose 旧实例并注册新实例，
    /// 只在首次解析时缓存会让工位继续读写已释放的客户端；本方法每次解析前对齐一次。
    /// 返回是否发生了实例替换（含绑定被移除）。
    /// </summary>
    private bool RefreshPlcBinding()
    {
        if (PlcName.Length == 0) return false;
        IPlcClient? bound = _hardwareRegistry!.Get(HardwareCategory.Plc, PlcName) as IPlcClient;
        if (ReferenceEquals(bound, _plc)) return false;
        _plc = bound;
        _testWordAccess = bound is null ? null : new PlcClientWordAccess(bound);
        lock (_pendingLock) _pollBackoff.Clear();
        // 地址权限表按实际绑定的 PLC 类型生成地址串（基恩士 DM / Modbus 数字）。
        InsulationResistancePlcAddressTables.Publish(StationNumber, _plcStationNumber, StationSettings, bound?.TypeId);
        return true;
    }

    private void ResolveSafetyInstrument(string expectedTypeId)
    {
        IInstrumentDevice? resolved;
        if (InstrumentName.Length > 0)
        {
            resolved = _hardwareRegistry!.Get(HardwareCategory.Instrument, InstrumentName) as IInstrumentDevice;
            if (resolved is null)
                _deviceResolutionError = $"未找到绑定仪表 {InstrumentName}";
            else if (!string.Equals(resolved.TypeId, expectedTypeId, StringComparison.OrdinalIgnoreCase))
            {
                _deviceResolutionError = $"绑定仪表 {InstrumentName} 类型为 {resolved.TypeId}，当前档案需要 {expectedTypeId}";
                resolved = null;
            }
        }
        else
        {
            IInstrumentDevice[] matches = [.. _hardwareRegistry!.Devices.OfType<IInstrumentDevice>()
                .Where(device => string.Equals(device.TypeId, expectedTypeId, StringComparison.OrdinalIgnoreCase))];
            resolved = matches.Length == 1 ? matches[0] : null;
            _deviceResolutionError = matches.Length switch
            {
                0 => $"未找到 {expectedTypeId} 仪表",
                1 => null,
                _ => $"找到多台 {expectedTypeId} 仪表，必须显式绑定"
            };
        }
        _instrument = resolved;
        if (resolved is not null) _deviceResolutionError = null;
    }

    /// <summary>编排层约 100ms 调用；只接受 PLC 启动请求，不对手动条码直接启动。</summary>
    public async Task PollIdleAsync(CancellationToken cancellationToken = default)
    {
        if (Machine is { } machine && !string.Equals(machine.CurrentState, InsulationResistanceStates.Wait, StringComparison.Ordinal)) return;
        if (!await _pollGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            ReportPollErrorOnce("上一轮待机轮询尚未结束，本轮跳过");
            return;
        }
        try
        {
            IPlcWordAccess? plc = ResolveWordAccess();
            if (plc is null) { ReportPollErrorOnce("未解析到 PLC，请检查工位 PLC 绑定"); return; }
            IReadOnlyList<SectionValidationError> addressErrors = [.. InsulationResistanceSectionValidator
                .ValidateStation(StationSettings, ResolveRunSettings())
                .Where(e => e.Key is "RT_Err_AddressRange" or "RT_Err_AddressOverlap" or "RT_Err_BarcodeLength")];
            if (addressErrors.Count > 0)
            {
                ReportPollErrorOnce("PLC 地址/条码配置无效：" + string.Join(";", addressErrors.Select(e => e.Member)));
                return;
            }
            if (!await PollInternalHeartbeatAsync(plc, cancellationToken).ConfigureAwait(false))
            {
                return;
            }
            await ReconcileAcknowledgementsAsync(plc, cancellationToken).ConfigureAwait(false);
            if (IsSafetyFaulted)
            {
                ReportPollErrorOnce("安全故障已锁存，禁止启动新测试：" + SafetyFault);
                return;
            }
            if (_deviceResolutionError is not null)
            {
                ReportPollErrorOnce(_deviceResolutionError);
                return;
            }
            bool anyQueued = false;
            foreach (InsulationResistanceSubStation sub in StationSettings.SubStations.Where(s => s.Enabled))
            {
                if (_pollBackoff.TryGetValue(sub.Name, out DateTimeOffset retryAt) && _clock() < retryAt) continue;
                InsulationResistancePlcHandshake handshake = InsulationResistancePlcHandshake.CreateForStation(plc, _plcStationNumber);
                try
                {
                    InsulationResistancePlcSnapshot snapshot = await BoundedAsync(() => handshake.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                    if (!snapshot.IsValidAck) throw new InvalidOperationException($"子站 {sub.Name} 应答字非法：{snapshot.AckWord}");
                    bool hasAck;
                    lock (_pendingLock) hasAck = _acknowledged.ContainsKey(sub.Name);
                    if (snapshot.ResetRequest)
                    {
                        await BoundedAsync(() => handshake.WriteAckAsync(InsulationResistanceAddressTable.AckIdle, cancellationToken), cancellationToken).ConfigureAwait(false);
                        await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
                        await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                        ForgetAcknowledgement(sub.Name);
                    }
                    else if (!snapshot.StartRequest)
                    {
                        if (hasAck)
                        {
                            await BoundedAsync(() => handshake.WriteAckAsync(InsulationResistanceAddressTable.AckIdle, cancellationToken), cancellationToken).ConfigureAwait(false);
                            await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
                            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                            ForgetAcknowledgement(sub.Name);
                        }
                    }
                    else if (!hasAck && !snapshot.IsBusy && !snapshot.IsResultReady
                             && string.Equals(Machine?.CurrentState, InsulationResistanceStates.Wait, StringComparison.Ordinal))
                    {
                        string barcode = await BoundedAsync(() => handshake.ReadBarcodeAsync(StationSettings.BarcodeLength, cancellationToken), cancellationToken).ConfigureAwait(false);
                        if (barcode.Length == 0) barcode = TakePendingBarcode() ?? string.Empty;
                        if (barcode.Length == 0 && StationSettings.TimestampFallbackWhenBarcodeEmpty)
                            barcode = _clock().ToString("yyyyMMddHHmmssfff");
                        if (barcode.Length == 0)
                            await BoundedAsync(() => handshake.WriteValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                        else
                            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                        await BoundedAsync(() => handshake.WriteAckAsync(InsulationResistanceAddressTable.AckTesting, cancellationToken), cancellationToken).ConfigureAwait(false);
                        lock (_pendingLock)
                        {
                            _acknowledged[sub.Name] = new(barcode.Length == 0 ? PlcAcknowledgementStage.ResultOwed : PlcAcknowledgementStage.Testing);
                            _barcodes[sub.Name] = barcode;
                            if (barcode.Length > 0 && !_pendingRuns.Contains(sub.Name)) _pendingRuns.Add(sub.Name);
                        }
                        anyQueued |= barcode.Length > 0;
                        if (barcode.Length == 0)
                        {
                            if (RequiresSafetyConfirmation(ResolveRunSettings())) BlockResultReady(sub.Name);
                            await ReconcileSideAsync(plc, sub, cancellationToken).ConfigureAwait(false);
                            ReportError(RequiresSafetyConfirmation(ResolveRunSettings())
                                ? "PLC 条码为空且无手动兜底，已阻断 PLC 结果就绪"
                                : "PLC 条码为空且无手动兜底，已回写 NG");
                        }
                    }
                    lock (_pendingLock) _pollBackoff.Remove(sub.Name);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    lock (_pendingLock)
                    {
                        if (!_acknowledged.ContainsKey(sub.Name)) _pollBackoff[sub.Name] = _clock() + PollBackoff;
                    }
                    ReportPollErrorOnce($"子站 {sub.Name} 握手失败：{ex.Message}");
                }
            }
            if (anyQueued) await FireEventAsync(InsulationResistanceEvents.Start, cancellationToken).ConfigureAwait(false);
        }
        finally { _pollGate.Release(); }
    }

    private async Task ReconcileAcknowledgementsAsync(IPlcWordAccess plc, CancellationToken cancellationToken)
    {
        string[] names;
        lock (_pendingLock) names = [.. _acknowledged.Keys];
        foreach (string name in names)
        {
            InsulationResistanceSubStation? sub = StationSettings.SubStations.FirstOrDefault(s => s.Enabled && s.Name == name);
            if (sub is null) continue;
            if (_pollBackoff.TryGetValue(name, out DateTimeOffset retryAt) && _clock() < retryAt) continue;
            try { await ReconcileSideAsync(plc, sub, cancellationToken).ConfigureAwait(false); lock (_pendingLock) _pollBackoff.Remove(name); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lock (_pendingLock) _pollBackoff[name] = _clock() + PollBackoff;
                ReportPollErrorOnce($"子站 {name} 握手恢复失败：{ex.Message}");
            }
        }
    }

    private async Task ReconcileSideAsync(IPlcWordAccess plc, InsulationResistanceSubStation sub,
        CancellationToken cancellationToken, bool abort = false)
    {
        InsulationResistancePlcHandshake handshake = InsulationResistancePlcHandshake.CreateForStation(plc, _plcStationNumber);
        InsulationResistancePlcSnapshot snapshot = await BoundedAsync(() => handshake.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!snapshot.IsValidAck) throw new InvalidOperationException($"子站 {sub.Name} 应答字非法：{snapshot.AckWord}");
        PlcAcknowledgementStage stage;
        lock (_pendingLock)
        {
            if (!_acknowledged.TryGetValue(sub.Name, out PlcAcknowledgement? ack)) return;
            stage = ack.Stage;
        }
        if (snapshot.ResetRequest || (!snapshot.StartRequest && snapshot.AckWord == InsulationResistanceAddressTable.AckTesting)
            || (stage == PlcAcknowledgementStage.AwaitingReset && !snapshot.StartRequest))
        {
            await BoundedAsync(() => handshake.WriteAckAsync(InsulationResistanceAddressTable.AckIdle, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            ForgetAcknowledgement(sub.Name);
            return;
        }
        if (IsResultReadyBlocked(sub.Name)) return;
        if ((stage is PlcAcknowledgementStage.ResultOwed || (abort && stage == PlcAcknowledgementStage.Testing)) && snapshot.StartRequest)
        {
            await BoundedAsync(() => handshake.WriteResultAsync(InsulationResistanceAddressTable.ResultNg, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteAckAsync(InsulationResistanceAddressTable.AckResultReady, cancellationToken), cancellationToken).ConfigureAwait(false);
            lock (_pendingLock) _acknowledged[sub.Name] = new(PlcAcknowledgementStage.AwaitingReset);
            return;
        }
        if (stage == PlcAcknowledgementStage.ResultWritten && snapshot.StartRequest)
        {
            await BoundedAsync(() => handshake.WriteAckAsync(InsulationResistanceAddressTable.AckResultReady, cancellationToken), cancellationToken).ConfigureAwait(false);
            lock (_pendingLock) _acknowledged[sub.Name] = new(PlcAcknowledgementStage.AwaitingReset);
            return;
        }
        if (stage == PlcAcknowledgementStage.Testing && !snapshot.StartRequest)
        {
            await BoundedAsync(() => handshake.WriteAckAsync(InsulationResistanceAddressTable.AckIdle, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            ForgetAcknowledgement(sub.Name);
        }
    }

    internal Task ReconcilePlcAcknowledgementsAsync()
    {
        IPlcWordAccess? plc = ResolveWordAccess();
        if (plc is null) return Task.CompletedTask;
        string[] names;
        lock (_pendingLock) names = [.. _acknowledged.Keys];
        return Task.WhenAll(names.Select(async name =>
        {
            InsulationResistanceSubStation? sub = StationSettings.SubStations.FirstOrDefault(s => s.Enabled && s.Name == name);
            if (sub is null) return;
            try { await ReconcileSideAsync(plc, sub, CancellationToken.None, abort: true).ConfigureAwait(false); }
            catch (Exception ex) { ReportPollErrorOnce($"子站 {name} 清理失败：{ex.Message}"); }
        }));
    }

    private static async Task BoundedAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(CleanupIoTimeout);
        try
        {
            await operation().WaitAsync(cts.Token).ConfigureAwait(false);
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
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(CleanupIoTimeout);
        try
        {
            return await operation().WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"PLC 读操作超过 {CleanupIoTimeout.TotalSeconds:0.#}s 未完成");
        }
    }

    private void ForgetAcknowledgement(string name)
    {
        lock (_pendingLock)
        {
            _acknowledged.Remove(name); _barcodes.Remove(name); _pendingRuns.Remove(name); _pollBackoff.Remove(name);
            _resultReadyBlocked.Remove(name);
        }
    }
    internal bool HasPlcAcknowledgement(string name) { lock (_pendingLock) return _acknowledged.ContainsKey(name); }
    internal void MarkPlcResultWritten(string name)
    {
        lock (_pendingLock) { if (_acknowledged.ContainsKey(name)) _acknowledged[name] = new(PlcAcknowledgementStage.ResultWritten); }
    }
    internal void MarkResultWritten(string name)
    {
        lock (_pendingLock) { if (_acknowledged.ContainsKey(name)) _acknowledged[name] = new(PlcAcknowledgementStage.AwaitingReset); _pendingRuns.Remove(name); }
    }
    internal IReadOnlyList<string> TakePendingRuns() { lock (_pendingLock) { IReadOnlyList<string> runs = [.. _pendingRuns]; _pendingRuns.Clear(); return runs; } }
    internal string GetBarcode(string name) { lock (_pendingLock) return _barcodes.GetValueOrDefault(name, string.Empty); }
    internal void ClearPendingRuns() { lock (_pendingLock) { _pendingRuns.Clear(); _barcodes.Clear(); } }
    private enum PlcAcknowledgementStage { Testing, ResultOwed, ResultWritten, AwaitingReset }
    private sealed record PlcAcknowledgement(PlcAcknowledgementStage Stage);

    public void SetPendingBarcode(string barcode) => Volatile.Write(ref _pendingBarcode, barcode);
    internal string? PendingBarcode => Volatile.Read(ref _pendingBarcode);
    private string? TakePendingBarcode() => Interlocked.Exchange(ref _pendingBarcode, null);
    private void ReportPollErrorOnce(string message)
    {
        if (_lastPollError == message) return;
        _lastPollError = message;
        AppLogger.Warn($"[{StationName}] {message}", Definition.ModuleId, category: LogCategory.Device);
    }

    private async Task<bool> PollInternalHeartbeatAsync(IPlcWordAccess plc, CancellationToken cancellationToken)
    {
        InsulationResistancePlcStationConfig stationConfig = InsulationResistancePlcStationMap.Resolve(_plcStationNumber);
        string key = string.Join('|', stationConfig.PlcStationNumber, stationConfig.HeartbeatReadAddress,
            stationConfig.HeartbeatWriteAddress, stationConfig.HeartbeatPeriodMs, stationConfig.HeartbeatTimeoutMs);
        if (_internalHeartbeat is null || !string.Equals(_internalHeartbeatKey, key, StringComparison.Ordinal))
        {
            _internalHeartbeat = new PlcInternalHeartbeatChannel(
                stationConfig.HeartbeatReadAddress,
                stationConfig.HeartbeatWriteAddress,
                stationConfig.HeartbeatPeriodMs,
                stationConfig.HeartbeatTimeoutMs,
                _clock);
            _internalHeartbeatKey = key;
        }
        if (!_internalHeartbeat.IsEnabled)
        {
            return true;
        }
        try
        {
            await _internalHeartbeat.PollAsync(
                (address, ct) => BoundedAsync(() => plc.ReadWordAsync(address, ct), ct),
                (address, value, ct) => BoundedAsync(() => plc.WriteWordAsync(address, value, ct), ct),
                _clock(), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportPollErrorOnce($"工站内部 PLC 心跳读写失败：{ex.Message}");
            return false;
        }
        if (_internalHeartbeat.IsTimedOut)
        {
            ReportPollErrorOnce("工站内部 PLC 心跳超时，暂停接单（收到回显后自动恢复）");
            return false;
        }
        return true;
    }

    public string ModuleId => Definition.ModuleId;
    public object? ModuleProfileSection => Profile?.ModuleSection;
    public IStateMachine StateMachine => Machine!;
    public bool IsIdle => string.Equals(Machine?.CurrentState, InsulationResistanceStates.Wait, StringComparison.Ordinal);
    public bool IsTesting => string.Equals(Machine?.CurrentState, InsulationResistanceStates.Testing, StringComparison.Ordinal);
    public string StationCode => SerialNumber ?? string.Empty;
    public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves() => [];
    public RuntimePhase GetPhase(string stateName) => stateName == InsulationResistanceStates.Testing ? RuntimePhase.RunForward : RuntimePhase.Idle;
    public string CurrentStateDisplayName => IsTesting
        ? LanguageManager.Instance.TryGet("RT_StateTesting") ?? "测试中"
        : LanguageManager.Instance.TryGet("RT_StateWait") ?? "待机";

    /// <summary>空闲启动：优先执行 PLC 已入队的请求；无请求时用主页手动条码启动全部启用子站（无 PLC 台架调试）。</summary>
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
                AppLogger.Warn($"[{StationName}] {message}", Definition.ModuleId, category: LogCategory.Test);
                throw new InvalidOperationException(message);
            }
            lock (_pendingLock)
            {
                foreach (InsulationResistanceSubStation sub in StationSettings.SubStations.Where(s => s.Enabled))
                {
                    _barcodes[sub.Name] = barcode;
                    if (!_pendingRuns.Contains(sub.Name)) _pendingRuns.Add(sub.Name);
                }
            }
        }
        return FireEventAsync(InsulationResistanceEvents.Start, cancellationToken);
    }
    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    { SetPendingBarcode(barcode); return Task.CompletedTask; }
    public Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    { TakePendingBarcode(); ClearPendingRuns(); SerialNumber = null; return FireEventAsync(InsulationResistanceEvents.Reset); }
    public Task OnStationStartedAsync(CancellationToken cancellationToken)
    {
        AppLogger.Info($"[{StationName}] PLC={ResolvePlc()?.Name ?? "-"} 仪器={ResolveInstrument()?.Name ?? "-"}",
            Definition.ModuleId, category: LogCategory.Device);
        return Task.CompletedTask;
    }
    public IPlcClient? PlcClient => ResolvePlc();
    public Task PushRunParametersAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public void RebindCollector(StationCollectorBinding binding) { }
    public void RebindPlc(IPlcClient plc, int stationNumber)
    {
        ArgumentNullException.ThrowIfNull(plc);
        _plcStationNumber = stationNumber;
        _plc = plc;
        _testWordAccess = new PlcClientWordAccess(plc);
        _lastResolveAttempt = DateTime.MinValue;
        lock (_pendingLock) _pollBackoff.Clear();
        InsulationResistancePlcAddressTables.Publish(StationNumber, _plcStationNumber, StationSettings, plc.TypeId);
    }
    public bool IsScanAwaitingState(string stateName) => false;
    public Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source) { }
    public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class InsulationResistanceSubStationCompletedEventArgs(
    InsulationResistanceRunResult result, GraphExecutionResult graph, string subStationName,
    string serialNumber, DateTime startedAt, DateTime finishedAt) : EventArgs
{
    public InsulationResistanceRunResult Result { get; } = result;
    public GraphExecutionResult Graph { get; } = graph;
    public string SubStationName { get; } = subStationName;
    public string SerialNumber { get; } = serialNumber;
    public DateTime StartedAt { get; } = startedAt;
    public DateTime FinishedAt { get; } = finishedAt;
}
