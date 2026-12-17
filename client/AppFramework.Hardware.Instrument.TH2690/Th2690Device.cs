using System.Text;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>
/// TH2690 硬件设备。连接仅执行 *IDN? 身份识别和受控安全停止/关源；
/// 不设置源电压、量程或启动测试，不解析测量结果，不执行 *RST/*FACT。
/// </summary>
public sealed class Th2690Device : HardwareDeviceBase, IInstrumentDevice, IInstrumentHeartbeatControl, ITh2690AutoReturnDevice, IInstrumentCommandSetProvider
{
    private static readonly TimeSpan SafetyShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly Th2690Transport _transport;
    private readonly Th2690ConnectionOptions _options;
    private readonly SemaphoreSlim _safetyGate = new(1, 1);
    private int _heartbeatSuppressCount;

    public Th2690Device(string name, Th2690ConnectionOptions options)
        : base(name, HardwareDeviceTypes.TH2690, "HSW_PluginTH2690", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = new Th2690Transport(_options.CommandTimeout, _options.CommandFormat);
        SubscribeTransport();
    }

    internal Th2690Device(string name, Th2690ConnectionOptions options, Th2690Transport transport)
        : base(name, HardwareDeviceTypes.TH2690, "HSW_PluginTH2690", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        SubscribeTransport();
    }

    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    public override HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.None;

    public InstrumentCommandSet CommandSet => _options.CommandFormat.CommandSet;

    public Th2690ConnectionMode Mode => _options.Mode;

    protected override bool PreserveErrorStateOnDisconnect => true;

    public Th2690Identity? LastIdentity { get; private set; }

    public async Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
    {
        string validated = Th2690Commands.ValidateQuery(command);
        try
        {
            string response = await _transport.QueryAsync(validated, _options.ResponseTimeout, cancellationToken).ConfigureAwait(false);
            MarkResponseReceivedOnline();
            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsLinkLost(ex))
        {
            MarkNoResponseOffline(ex.Message);
            throw;
        }
    }

    public Task<string> QueryIdentityAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.IdentityQuery, cancellationToken);

    public Task<string> QuerySourceFunctionAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.SourceFunctionQuery, cancellationToken);

    public Task<string> QueryAmmeterFunctionAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.AmmeterFunctionQuery, cancellationToken);

    public Task<string> QueryAutoReturnAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.AutoReturnQuery, cancellationToken);

    public async Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        string validated = Th2690Commands.ValidateSend(command);
        try
        {
            await _transport.SendAsync(validated, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsLinkLost(ex))
        {
            MarkNoResponseOffline(ex.Message);
            throw;
        }
    }

    private static bool IsLinkLost(Exception ex)
        => ex is TimeoutException or IOException
           || ex is InvalidOperationException
              && (ex.Message.Contains("connection is closed", StringComparison.OrdinalIgnoreCase)
                  || ex.Message.Contains("connection is lost", StringComparison.OrdinalIgnoreCase)
                  || ex.Message.Contains("connection lost", StringComparison.OrdinalIgnoreCase));

    /// <summary>依次发送受控安全停止序列；即使单条失败也继续尝试其余命令。</summary>
    public async Task ExecuteControlledSafetyStopAsync(CancellationToken cancellationToken = default)
    {
        await _safetyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SafetyStopCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _safetyGate.Release();
        }
    }

    /// <summary>安全停止序列本体；调用方必须已持有 <see cref="_safetyGate"/>。</summary>
    private async Task SafetyStopCoreAsync(CancellationToken cancellationToken)
    {
        List<Exception> failures = [];
        foreach (string command in Th2690Commands.SafetyStopSequence)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await SendAsync(command, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }

        if (failures.Count > 0)
        {
            SetState(HardwareConnectionState.Error);
            throw new InvalidOperationException(
                $"TH2690 controlled safety stop was only partially accepted ({failures.Count} command(s) failed).",
                failures[0]);
        }
    }

    /// <summary>
    /// 执行一次受控绝缘测量：源关闭态下配置 → 读回关键参数 → 加压触发 → 稳定等待 → 取数 → 安全停止。
    /// <para>
    /// 加压命令（<c>FUNC:AMMET ON</c> / <c>FUNC:SRC ON</c> / <c>FUNC:RUN</c>）只在本次序列内下发，
    /// 通用 <see cref="SendAsync"/> 白名单仍然拒绝它们——调试页与自由命令无法加压。
    /// </para>
    /// <para>
    /// 无论成功、失败还是被取消，都用独立超时尝试安全停止；安全停止未全部生效时抛异常，
    /// 由模块侧锁存安全故障并阻断 PLC 结果就绪。
    /// </para>
    /// </summary>
    public async Task<Th2690MeasurementOutcome> ExecuteMeasurementAsync(
        Th2690MeasurementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await _safetyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Th2690MeasurementOutcome? outcome = null;
        Exception? failure = null;
        Exception? safetyFailure = null;
        try
        {
            try
            {
                outcome = await RunMeasurementCoreAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            try
            {
                using CancellationTokenSource safetyCts = new(SafetyShutdownTimeout);
                await SafetyStopCoreAsync(safetyCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                safetyFailure = ex;
                SetState(HardwareConnectionState.Error);
                AppendLog(
                    HardwareLogLevel.Error,
                    $"TH2690 post-measurement safety stop failed: {ex.Message}; verify hardware interlock and discharge manually.");
            }
        }
        finally
        {
            _safetyGate.Release();
        }

        if (safetyFailure is not null)
        {
            throw new InvalidOperationException(
                "TH2690 测量后安全停止未全部生效，禁止继续下一轮；请人工确认源已关闭并完成放电。",
                safetyFailure);
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return outcome!;
    }

    /// <summary>
    /// 自动返回模式测量：确认源关闭、自动返回开启与联锁后，按固定顺序加压触发并接收主动返回帧；
    /// 无论成功、失败或取消，收尾都执行停止、关源、关电流表并关闭自动返回。
    /// </summary>
    public async Task<Th2690AutoReturnOutcome> ExecuteAutoReturnMeasurementAsync(
        Th2690AutoReturnRequest request,
        Func<string, bool>? onFrame = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxAcquisitionDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(request));

        await _safetyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Th2690AutoReturnOutcome? outcome = null;
        Exception? failure = null;
        Exception? safetyFailure = null;
        try
        {
            try
            {
                outcome = await RunAutoReturnCoreAsync(request, onFrame, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            try
            {
                using CancellationTokenSource safetyCts = new(SafetyShutdownTimeout);
                await AutoReturnCleanupCoreAsync(safetyCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                safetyFailure = ex;
                SetState(HardwareConnectionState.Error);
                AppendLog(HardwareLogLevel.Error,
                    $"TH2690 post-measurement cleanup failed: {ex.Message}; verify hardware interlock and discharge manually.");
            }
        }
        finally
        {
            _safetyGate.Release();
        }

        if (safetyFailure is not null)
        {
            throw new InvalidOperationException(
                "TH2690 测量后安全收尾未全部生效，禁止继续下一轮；请人工确认源已关闭并完成放电。",
                safetyFailure);
        }
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return outcome!;
    }

    private async Task AutoReturnCleanupCoreAsync(CancellationToken cancellationToken)
    {
        List<Exception> failures = [];
        foreach (string command in Th2690Commands.AutoReturnCleanupSequence)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _transport.SendAsync(command, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }
        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                $"TH2690 controlled cleanup was only partially accepted ({failures.Count} command(s) failed).",
                failures[0]);
        }
    }

    private async Task<Th2690AutoReturnOutcome> RunAutoReturnCoreAsync(
        Th2690AutoReturnRequest request, Func<string, bool>? onFrame, CancellationToken cancellationToken)
    {
        string sourceState = await QueryAsync(Th2690Commands.SourceFunctionQuery, cancellationToken).ConfigureAwait(false);
        if (!IsOffState(sourceState))
            throw new InvalidOperationException($"TH2690 源在测量前未处于关闭态（{sourceState}），拒绝加压。");

        string autoReturn = await QueryAsync(Th2690Commands.AutoReturnQuery, cancellationToken).ConfigureAwait(false);
        if (!IsOnState(autoReturn))
            throw new InvalidOperationException($"TH2690 自动返回未开启（{autoReturn}），拒绝启动自动返回测量。");

        string interlock = await QueryAsync(Th2690Commands.InterlockQuery, cancellationToken).ConfigureAwait(false);
        if (request.InterlockRequired && !IsOnState(interlock))
            throw new InvalidOperationException($"TH2690 联锁未打开（{interlock}），禁止施加超过 20V 的电压。");

        List<string> frames = [];
        TaskCompletionSource<bool> stopRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Exception> callbackFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object frameSync = new();
        void Handler(object? sender, InstrumentDataReceivedEventArgs e)
        {
            lock (frameSync) frames.Add(e.Data);
            try
            {
                if (onFrame?.Invoke(e.Data) == true) stopRequested.TrySetResult(true);
            }
            catch (Exception ex)
            {
                callbackFailure.TrySetResult(ex);
                stopRequested.TrySetResult(true);
            }
        }

        _transport.DataReceived += Handler;
        try
        {
            await _transport.SendAsync(Th2690Commands.AmmeterOn, cancellationToken).ConfigureAwait(false);
            await _transport.SendAsync(Th2690Commands.SourceOn, cancellationToken).ConfigureAwait(false);
            await _transport.SendAsync(Th2690Commands.Run, cancellationToken).ConfigureAwait(false);

            TimeSpan settle = TimeSpan.FromSeconds(request.TriggerDelaySeconds + request.SourceStartDelaySeconds);
            if (settle > TimeSpan.Zero)
                await Task.Delay(settle, cancellationToken).ConfigureAwait(false);
            TimeSpan remaining = request.MaxAcquisitionDuration - settle;
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;

            using CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task delay = Task.Delay(remaining, waitCts.Token);
            Task completed = await Task.WhenAny(stopRequested.Task, callbackFailure.Task, delay).ConfigureAwait(false);
            if (callbackFailure.Task.IsCompleted)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(await callbackFailure.Task.ConfigureAwait(false)).Throw();
            if (completed == delay)
                await delay.ConfigureAwait(false);
            else
                waitCts.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            _transport.DataReceived -= Handler;
        }

        lock (frameSync)
        {
            AppendLog(HardwareLogLevel.Info, $"TH2690 auto-return captured {frames.Count} frame(s).");
            return new Th2690AutoReturnOutcome([.. frames]);
        }
    }

    private async Task<Th2690MeasurementOutcome> RunMeasurementCoreAsync(
        Th2690MeasurementRequest request, CancellationToken cancellationToken)
    {
        string sourceState = await QueryAsync(Th2690Commands.SourceFunctionQuery, cancellationToken).ConfigureAwait(false);
        if (!IsOffState(sourceState))
        {
            throw new InvalidOperationException($"TH2690 源在测量前未处于关闭态（{sourceState}），拒绝配置与加压。");
        }

        foreach (string command in BuildConfiguration(request))
        {
            await SendAsync(command, cancellationToken).ConfigureAwait(false);
        }

        string sourceValue = await QueryAsync(Th2690Commands.SourceValueQuery, cancellationToken).ConfigureAwait(false);
        double tolerance = Math.Max(0.05, Math.Abs(request.SourceVoltageV) * 0.01);
        if (!TryReadNumber(sourceValue, out double readbackVolts)
            || Math.Abs(readbackVolts - request.SourceVoltageV) > tolerance)
        {
            throw new InvalidOperationException(
                $"TH2690 源电压读回与设定不符（设定 {request.SourceVoltageV}V，读回 {sourceValue}），禁止加压。");
        }

        string interlock = await QueryAsync(Th2690Commands.InterlockQuery, cancellationToken).ConfigureAwait(false);
        if (request.InterlockRequired && !IsOnState(interlock))
        {
            throw new InvalidOperationException($"TH2690 联锁未打开（{interlock}），禁止施加超过 20V 的电压。");
        }

        string timeBefore = await QueryAsync(Th2690Commands.FetchTimeQuery, cancellationToken).ConfigureAwait(false);

        await _transport.SendAsync(Th2690Commands.AmmeterOn, cancellationToken).ConfigureAwait(false);
        await _transport.SendAsync(Th2690Commands.SourceOn, cancellationToken).ConfigureAwait(false);
        await _transport.SendAsync(Th2690Commands.Run, cancellationToken).ConfigureAwait(false);

        // 稳定等待期间不下发任何命令：传输层在查询超时会主动拆链，测量过程不能被打断。
        TimeSpan settle = TimeSpan.FromSeconds(request.TriggerDelaySeconds + request.SourceStartDelaySeconds);
        if (settle > TimeSpan.Zero)
        {
            await Task.Delay(settle, cancellationToken).ConfigureAwait(false);
        }

        string raw = await _transport.QueryAsync(
            Th2690Commands.FetchAllWithStatusQuery,
            _options.ResponseTimeout,
            cancellationToken).ConfigureAwait(false);
        string timeAfter = await QueryAsync(Th2690Commands.FetchTimeQuery, cancellationToken).ConfigureAwait(false);

        AppendLog(
            HardwareLogLevel.Info,
            $"TH2690 measurement captured; timeBefore=\"{Escape(timeBefore)}\" timeAfter=\"{Escape(timeAfter)}\" raw=\"{Escape(raw)}\"");

        return new Th2690MeasurementOutcome(raw, timeBefore, timeAfter);
    }

    /// <summary>源关闭态下的固定配置序列；顺序固定，先定功能与模式，再定源与量程。</summary>
    private static IEnumerable<string> BuildConfiguration(Th2690MeasurementRequest request)
    {
        yield return Th2690Commands.FunctionResistance;
        yield return Th2690Commands.MeasureModeSingle;
        yield return Th2690Commands.AutoReturnOff;
        yield return Th2690Commands.ZeroOff;
        // 联锁一律打开：超过 20V 时由仪器强制要求联锁端子短接，未接线即拒绝输出。
        yield return Th2690Commands.InterlockOn;
        yield return Th2690Commands.GroundMode(request.GroundMode);
        yield return Th2690Commands.CurrentLimitResistor(request.CurrentLimitResistor);
        yield return Th2690Commands.SourceOffState(request.SourceOffState);
        yield return Th2690Commands.SourceRange(request.SourceRange);
        yield return Th2690Commands.SourceValue(request.SourceVoltageV);
        yield return Th2690Commands.ResistanceRange(request.ResistanceRange);
        yield return Th2690Commands.ResistanceSpeed(request.TestSpeed);
        yield return Th2690Commands.CalculationMode(request.CalculationMode);
        yield return Th2690Commands.TriggerDelay(request.TriggerDelaySeconds);
        yield return Th2690Commands.SourceStartDelay(request.SourceStartDelaySeconds);
    }

    private static bool IsOffState(string? response)
    {
        string text = response?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return false;
        }

        return text.Equals("OFF", StringComparison.OrdinalIgnoreCase)
            || text.Equals("0", StringComparison.Ordinal)
            || text.Contains("OFF", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOnState(string? response)
    {
        string text = response?.Trim() ?? string.Empty;
        return text.Length > 0
            && !IsOffState(text)
            && (text.Equals("ON", StringComparison.OrdinalIgnoreCase)
                || text.Equals("1", StringComparison.Ordinal)
                || text.Contains("ON", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>从回包里取首个数值片段（回包可能带单位或前缀；无法解析一律按失败处理）。</summary>
    private static bool TryReadNumber(string? response, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(response))
        {
            return false;
        }

        string text = response.Trim();
        int start = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsDigit(c) || c == '+' || c == '-' || c == '.')
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return false;
        }

        int end = start;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] is '+' or '-' or '.' or 'e' or 'E'))
        {
            end++;
        }

        return double.TryParse(
                text[start..end],
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out value)
            && double.IsFinite(value);
    }

    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        if (!_transport.IsOpen)
        {
            if (_options.Mode == Th2690ConnectionMode.Lan)
            {
                AppendLog(
                    HardwareLogLevel.Warn,
                    "LAN Raw TCP + LF is an unconfirmed candidate implementation; transport and response framing require bench validation.");
            }

            await _transport.OpenAsync(_options, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            string identityText = await _transport.QueryAsync(
                    Th2690Commands.IdentityQuery,
                    _options.HandshakeTimeout,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!Th2690Identity.TryParse(identityText, out Th2690Identity? identity) || identity is null)
            {
                throw new InvalidOperationException($"*IDN? did not identify an explicit TH2690: {identityText}");
            }

            LastIdentity = identity;
            AppendLog(HardwareLogLevel.Info, $"TH2690 identity accepted: {identity.Raw}");
            await ExecuteControlledSafetyStopAsync(cancellationToken).ConfigureAwait(false);
            AppendLog(
                HardwareLogLevel.Info,
                "Controlled safety stop completed (FUNC:STOP; FUNC:SRC OFF; FUNC:AMMET OFF); no source settings or test start were sent.");
            return true;
        }
        catch
        {
            await BestEffortSafetyStopAndCloseAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected override async Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        await BestEffortSafetyStopAndCloseAsync().ConfigureAwait(false);
    }

    public IDisposable SuppressHeartbeat()
    {
        if (Interlocked.Increment(ref _heartbeatSuppressCount) == 1)
        {
            AppendLog(HardwareLogLevel.Info, "TH2690 heartbeat probing suspended.");
        }

        return new HeartbeatLease(this);
    }

    private async Task BestEffortSafetyStopAndCloseAsync()
    {
        using CancellationTokenSource gateCts = new();
        gateCts.CancelAfter(SafetyShutdownTimeout);
        bool entered = false;
        bool shutdownFailed = false;
        try
        {
            try
            {
                await _safetyGate.WaitAsync(gateCts.Token).ConfigureAwait(false);
                entered = true;
            }
            catch (OperationCanceledException)
            {
                shutdownFailed = true;
                AppendLog(HardwareLogLevel.Error, "TH2690 safety-stop gate timed out; closing transport without further writes.");
                return;
            }

            if (!_transport.CanAttemptSafetyWrite)
            {
                return;
            }

            foreach (string command in Th2690Commands.SafetyStopSequence)
            {
                using CancellationTokenSource cts = new();
                cts.CancelAfter(SafetyShutdownTimeout);
                try
                {
                    await _transport.SendSafetyCommandAsync(command, cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    shutdownFailed = true;
                    AppendLog(
                        HardwareLogLevel.Error,
                        $"TH2690 best-effort safety command failed ({command}): {ex.Message}; verify hardware interlock and discharge manually.");
                }
            }
        }
        finally
        {
            if (entered)
            {
                _safetyGate.Release();
            }

            try
            {
                await _transport.CloseAsync().ConfigureAwait(false);
            }
            catch
            {
                shutdownFailed = true;
                throw;
            }
            finally
            {
                if (shutdownFailed)
                {
                    SetState(HardwareConnectionState.Error);
                }
            }
        }
    }

    private void SubscribeTransport()
    {
        _transport.DataReceived += OnTransportDataReceived;
        _transport.Trace += OnTransportTrace;
        _transport.ConnectionLost += OnTransportConnectionLost;
    }

    private void OnTransportDataReceived(object? sender, InstrumentDataReceivedEventArgs e)
    {
        TouchDataReceived();
        DataReceived?.Invoke(this, e);
    }

    private void OnTransportTrace(object? sender, Th2690TraceEventArgs e)
    {
        string direction = e.Direction == Th2690TraceDirection.Transmit ? "TX" : "RX";
        string text = Encoding.ASCII.GetString(e.Data);
        string hex = Convert.ToHexString(e.Data);
        AppendLog(HardwareLogLevel.Info, $"[{direction}] text=\"{Escape(text)}\" hex={hex}");
        if (e.Direction == Th2690TraceDirection.Receive && e.Data.Length > 0)
        {
            MarkResponseReceivedOnline();
        }
    }

    private void OnTransportConnectionLost(object? sender, IOException e)
    {
        AppendLog(HardwareLogLevel.Error, $"TH2690 communication lost: {e.Message}; device enters fault state and never restarts a test.");
        MarkNoResponseOffline(e.Message);
        SetState(HardwareConnectionState.Error);
        _ = SafeShutdownAfterConnectionLossAsync();
    }

    private async Task SafeShutdownAfterConnectionLossAsync()
    {
        try
        {
            await BestEffortSafetyStopAndCloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppendLog(HardwareLogLevel.Error, $"TH2690 close after communication loss failed: {ex.Message}");
        }
    }

    private static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace("\0", "\\0", StringComparison.Ordinal);

    protected override void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        _transport.DataReceived -= OnTransportDataReceived;
        _transport.Trace -= OnTransportTrace;
        _transport.ConnectionLost -= OnTransportConnectionLost;
        if (_transport.CanAttemptSafetyWrite)
        {
            BestEffortSafetyStopAndCloseAsync().GetAwaiter().GetResult();
        }

        _transport.Dispose();
    }

    private sealed class HeartbeatLease(Th2690Device device) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return;
            }

            if (Interlocked.Decrement(ref device._heartbeatSuppressCount) == 0)
            {
                device.AppendLog(HardwareLogLevel.Info, "TH2690 heartbeat probing resumed.");
            }
        }
    }
}
