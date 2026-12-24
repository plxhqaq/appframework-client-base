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
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly SemaphoreSlim _profileApplyGate = new(1, 1);
    private readonly List<string> _pendingRuns = [];
    private readonly Dictionary<string, string> _barcodes = new(StringComparer.Ordinal);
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
    private string? _deviceResolutionError;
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

    /// <summary>把当前档案的 TH2690 设置一次性写入在线仪表（档案切换/重连/重连后在线边沿触发）。</summary>
    public async Task<bool> ApplySelectedProfileAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        await _profileApplyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            InsulationResistanceProfileSection? profile = RunSettings;
            IInstrumentDevice? instrument = ResolveInstrument();
            if (profile is null || instrument is null || instrument.State != HardwareConnectionState.Connected)
            {
                _instrumentWasOnline = false;
                _appliedProfileInstrument = null;
                _appliedProfileSignature = null;
                return false;
            }

            string signature = Th2690InsulationEngine.BuildProfileSignature(profile);
            if (!force
                && string.Equals(_appliedProfileSignature, signature, StringComparison.Ordinal)
                && ReferenceEquals(_appliedProfileInstrument, instrument))
            {
                _instrumentWasOnline = true;
                return true;
            }

            try
            {
                TimeSpan queryTimeout = TimeSpan.FromMilliseconds(Math.Clamp(profile.TriggerTimeoutMs, 1000, 5000));
                Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), queryTimeout);
                await writer.ApplyProfileAsync(profile.Th2690 ?? new Th2690ProfileSettings(), cancellationToken)
                    .ConfigureAwait(false);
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
                    Definition.ModuleId, category: LogCategory.Device);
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

        InsulationResistanceProfileSection? profile = RunSettings;
        if (profile is null)
        {
            _instrumentWasOnline = true;
            return;
        }

        string signature = Th2690InsulationEngine.BuildProfileSignature(profile);
        bool onlineEdge = !_instrumentWasOnline || !ReferenceEquals(instrument, _appliedProfileInstrument);
        bool profileChanged = !string.Equals(signature, _appliedProfileSignature, StringComparison.Ordinal);
        if (!onlineEdge && !profileChanged)
        {
            _instrumentWasOnline = true;
            return;
        }

        DateTime now = _clock().UtcDateTime;
        if ((now - _lastProfileApplyAttempt).TotalMilliseconds < 1000)
            return;
        _lastProfileApplyAttempt = now;
        await ApplySelectedProfileAsync(force: false, cancellationToken).ConfigureAwait(false);
    }
    public IPlcClient? ResolvePlc() { EnsureDevices(); return _plc; }
    public IPlcWordAccess? ResolveWordAccess() { EnsureDevices(); return _testWordAccess; }

    private void EnsureDevices()
    {
        if (_hardwareRegistry is null) return;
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
        ResolveInstrumentStrict(expectedTypeId);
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

    private void ResolveInstrumentStrict(string expectedTypeId)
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
        if (!await _pollGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            ReportPollErrorOnce("上一轮待机轮询尚未结束，本轮跳过");
            return;
        }
        try
        {
            await SyncProfileToInstrumentAsync(cancellationToken).ConfigureAwait(false);
            IPlcWordAccess? plc = ResolveWordAccess();
            if (plc is null) { ReportPollErrorOnce("未解析到 PLC，请检查工位 PLC 绑定"); return; }
            if (Machine is { } activeMachine
                && !string.Equals(activeMachine.CurrentState, InsulationResistanceStates.Wait, StringComparison.Ordinal))
            {
                // 测试执行期间仍需响应 PLC 触发握手（触发复位后清零收触发完成位），不启动新测试
                await ReconcileTriggerRepliesAsync(plc, cancellationToken).ConfigureAwait(false);
                return;
            }
            IReadOnlyList<SectionValidationError> addressErrors = [.. InsulationResistanceSectionValidator
                .ValidateStation(StationSettings, ResolveRunSettings())
                .Where(e => e.Key is "RT_Err_AddressRange" or "RT_Err_AddressOverlap" or "RT_Err_BarcodeLength"
                    or "RT_Err_SerialNumberStartAddress" or "RT_Err_ResultReceivedTimeout")];
            if (addressErrors.Count > 0)
            {
                ReportPollErrorOnce("PLC 地址/条码配置无效：" + string.Join(";", addressErrors.Select(e => e.Member)));
                return;
            }
            await ReconcileAcknowledgementsAsync(plc, cancellationToken).ConfigureAwait(false);
            if (_deviceResolutionError is not null)
            {
                ReportPollErrorOnce(_deviceResolutionError);
                return;
            }
            bool anyQueued = false;
            foreach (InsulationResistanceSubStation sub in StationSettings.SubStations.Where(s => s.Enabled))
            {
                if (_pollBackoff.TryGetValue(sub.Name, out DateTimeOffset retryAt) && _clock() < retryAt) continue;
                InsulationResistancePlcHandshake handshake = CreateHandshake(plc);
                try
                {
                    InsulationResistancePlcSnapshot snapshot = await BoundedAsync(() => handshake.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                    if (!snapshot.IsValidAck) throw new InvalidOperationException($"子站 {sub.Name} 应答字非法：{snapshot.AckWord}");
                    await ApplyTriggerReplyAsync(handshake, snapshot, cancellationToken).ConfigureAwait(false);
                    bool hasAck;
                    lock (_pendingLock) hasAck = _acknowledged.ContainsKey(sub.Name);
                    if (snapshot.ResetRequest)
                    {
                        await BoundedAsync(() => handshake.WriteTestCompleteAsync(false, cancellationToken), cancellationToken).ConfigureAwait(false);
                        await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
                        await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                        ForgetAcknowledgement(sub.Name);
                    }
                    else if (!hasAck && snapshot.StartRequest && !snapshot.IsResultReady
                             && string.Equals(Machine?.CurrentState, InsulationResistanceStates.Wait, StringComparison.Ordinal))
                    {
                        string barcode = await BoundedAsync(() => handshake.ReadBarcodeAsync(StationSettings.BarcodeLength, cancellationToken), cancellationToken).ConfigureAwait(false);
                        if (barcode.Length == 0) barcode = TakePendingBarcode() ?? string.Empty;
                        if (barcode.Length == 0 && StationSettings.TimestampFallbackWhenBarcodeEmpty)
                            barcode = _clock().ToString("yyyyMMddHHmmssfff");
                        if (barcode.Length > 0)
                            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                        lock (_pendingLock)
                        {
                            _acknowledged[sub.Name] = NewAcknowledgement(barcode.Length == 0 ? PlcAcknowledgementStage.ResultOwed : PlcAcknowledgementStage.Testing);
                            _barcodes[sub.Name] = barcode;
                            if (barcode.Length > 0 && !_pendingRuns.Contains(sub.Name)) _pendingRuns.Add(sub.Name);
                        }
                        anyQueued |= barcode.Length > 0;
                        if (barcode.Length == 0)
                        {
                            await ReconcileSideAsync(plc, sub, cancellationToken).ConfigureAwait(false);
                            ReportError("PLC 条码为空且无手动兜底，已回写 NG");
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

    private async Task ReconcileTriggerRepliesAsync(IPlcWordAccess plc, CancellationToken cancellationToken)
    {
        foreach (InsulationResistanceSubStation sub in StationSettings.SubStations.Where(s => s.Enabled))
        {
            if (_pollBackoff.TryGetValue(sub.Name, out DateTimeOffset retryAt) && _clock() < retryAt) continue;
            try
            {
                InsulationResistancePlcHandshake handshake = CreateHandshake(plc);
                InsulationResistancePlcSnapshot snapshot = await BoundedAsync(
                    () => handshake.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                await ApplyTriggerReplyAsync(handshake, snapshot, cancellationToken).ConfigureAwait(false);
                lock (_pendingLock) _pollBackoff.Remove(sub.Name);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lock (_pendingLock) _pollBackoff[sub.Name] = _clock() + PollBackoff;
                ReportPollErrorOnce($"子站 {sub.Name} 触发握手失败：{ex.Message}");
            }
        }
    }

    private async Task ApplyTriggerReplyAsync(
        InsulationResistancePlcHandshake handshake,
        InsulationResistancePlcSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        if (snapshot.StartRequest == snapshot.TriggerReply) return;
        bool reply = snapshot.StartRequest;
        await BoundedAsync(() => handshake.WriteTriggerReplyAsync(reply, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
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
        InsulationResistancePlcHandshake handshake = CreateHandshake(plc);
        InsulationResistancePlcSnapshot snapshot = await BoundedAsync(() => handshake.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!snapshot.IsValidAck) throw new InvalidOperationException($"子站 {sub.Name} 应答字非法：{snapshot.AckWord}");
        await ApplyTriggerReplyAsync(handshake, snapshot, cancellationToken).ConfigureAwait(false);
        PlcAcknowledgementStage stage;
        DateTimeOffset since;
        lock (_pendingLock)
        {
            if (!_acknowledged.TryGetValue(sub.Name, out PlcAcknowledgement? ack)) return;
            stage = ack.Stage;
            since = ack.Since;
        }
        if (snapshot.ResetRequest)
        {
            await BoundedAsync(() => handshake.WriteTestCompleteAsync(false, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteResultAsync(0, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BoundedAsync(() => handshake.ClearValidationFailAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            ForgetAcknowledgement(sub.Name);
            return;
        }
        if (stage is PlcAcknowledgementStage.ResultOwed || (abort && stage == PlcAcknowledgementStage.Testing))
        {
            await BoundedAsync(() => handshake.WriteResultAsync(InsulationResistanceAddressTable.ResultNg, cancellationToken), cancellationToken).ConfigureAwait(false);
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

    internal InsulationResistancePlcHandshake CreateHandshake(IPlcWordAccess plc)
    {
        InsulationResistancePlcStationConfig config = InsulationResistancePlcStationMap.Resolve(_plcStationNumber);
        int barcodeWord = PlcAddressFormat.TryParseWordAddress(StationSettings.SerialNumberStartAddress, out int custom)
            ? custom
            : config.BarcodeWord;
        return new InsulationResistancePlcHandshake(plc, config with { BarcodeWord = barcodeWord });
    }

    private TimeSpan ResultReceivedTimeout
        => TimeSpan.FromMilliseconds(Math.Clamp(StationSettings.ResultReceivedTimeoutMs, 100, 60000));

    private async Task ReleaseAwaitingResetAsync(InsulationResistancePlcHandshake handshake, InsulationResistanceSubStation sub)
    {
        AppLogger.Warn(
            $"[{StationName}] 子站 {sub.Name} 等待收结果完成信号超时（{ResultReceivedTimeout.TotalMilliseconds:0}ms），跳过等待并继续后续流程",
            Definition.ModuleId,
            category: LogCategory.Device);
        try
        {
            await BoundedAsync(() => handshake.WriteTestCompleteAsync(false, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            await BoundedAsync(() => handshake.WriteResultAsync(0, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            await BoundedAsync(() => handshake.ClearValidationFailAsync(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogger.Warn(
                $"[{StationName}] 子站 {sub.Name} 超时后清理 PLC 握手位失败：{ex.Message}",
                Definition.ModuleId,
                category: LogCategory.Device);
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
        }
    }
    internal bool HasPlcAcknowledgement(string name) { lock (_pendingLock) return _acknowledged.ContainsKey(name); }
    internal void MarkPlcResultWritten(string name)
    {
        lock (_pendingLock) { if (_acknowledged.ContainsKey(name)) _acknowledged[name] = NewAcknowledgement(PlcAcknowledgementStage.ResultWritten); }
    }
    internal void MarkResultWritten(string name)
    {
        lock (_pendingLock) { if (_acknowledged.ContainsKey(name)) _acknowledged[name] = NewAcknowledgement(PlcAcknowledgementStage.AwaitingReset); _pendingRuns.Remove(name); }
    }
    internal IReadOnlyList<string> TakePendingRuns() { lock (_pendingLock) { IReadOnlyList<string> runs = [.. _pendingRuns]; _pendingRuns.Clear(); return runs; } }
    internal string GetBarcode(string name) { lock (_pendingLock) return _barcodes.GetValueOrDefault(name, string.Empty); }
    internal void ClearPendingRuns() { lock (_pendingLock) { _pendingRuns.Clear(); _barcodes.Clear(); } }
    private PlcAcknowledgement NewAcknowledgement(PlcAcknowledgementStage stage) => new(stage, _clock());
    private enum PlcAcknowledgementStage { Testing, ResultOwed, ResultWritten, AwaitingReset }
    private sealed record PlcAcknowledgement(PlcAcknowledgementStage Stage, DateTimeOffset Since);

    public void SetPendingBarcode(string barcode) => Volatile.Write(ref _pendingBarcode, barcode);
    internal string? PendingBarcode => Volatile.Read(ref _pendingBarcode);
    private string? TakePendingBarcode() => Interlocked.Exchange(ref _pendingBarcode, null);
    private void ReportPollErrorOnce(string message)
    {
        if (_lastPollError == message) return;
        _lastPollError = message;
        AppLogger.Warn($"[{StationName}] {message}", Definition.ModuleId, category: LogCategory.Device);
    }

    public string ModuleId => Definition.ModuleId;
    public object? ModuleProfileSection => Profile?.ModuleSection;
    public IStateMachine StateMachine => Machine!;
    public bool IsIdle => string.Equals(Machine?.CurrentState, InsulationResistanceStates.Wait, StringComparison.Ordinal);
    public bool IsTesting => string.Equals(Machine?.CurrentState, InsulationResistanceStates.Testing, StringComparison.Ordinal);
    public string StationCode => SerialNumber ?? string.Empty;
    public bool UsesInAppErrorNotification => true;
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
        _ = ApplySelectedProfileAsync();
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
