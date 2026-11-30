using System.Text;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>
/// TH2690 硬件设备。连接仅执行 *IDN? 身份识别和受控安全停止/关源；
/// 不设置源电压、量程或启动测试，不解析测量结果，不执行 *RST/*FACT。
/// </summary>
public sealed class Th2690Device : HardwareDeviceBase, IInstrumentDevice, IInstrumentHeartbeatControl
{
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(3);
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
        _transport = new Th2690Transport(_options.CommandTimeout);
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

    public Th2690ConnectionMode Mode => _options.Mode;

    protected override bool PreserveErrorStateOnDisconnect => true;

    public Th2690Identity? LastIdentity { get; private set; }

    public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
    {
        string validated = Th2690Commands.ValidateQuery(command);
        return _transport.QueryAsync(validated, _options.ResponseTimeout, cancellationToken);
    }

    public Task<string> QueryIdentityAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.IdentityQuery, cancellationToken);

    public Task<string> QuerySourceFunctionAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.SourceFunctionQuery, cancellationToken);

    public Task<string> QueryAmmeterFunctionAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.AmmeterFunctionQuery, cancellationToken);

    public Task<string> QueryAutoReturnAsync(CancellationToken cancellationToken = default)
        => QueryAsync(Th2690Commands.AutoReturnQuery, cancellationToken);

    public Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        string validated = Th2690Commands.ValidateSend(command);
        return _transport.SendAsync(validated, cancellationToken);
    }

    /// <summary>依次发送受控安全停止序列；即使单条失败也继续尝试其余命令。</summary>
    public async Task ExecuteControlledSafetyStopAsync(CancellationToken cancellationToken = default)
    {
        await _safetyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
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
        finally
        {
            _safetyGate.Release();
        }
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

    protected override async Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _heartbeatSuppressCount) > 0)
        {
            return true;
        }

        if (State != HardwareConnectionState.Connected)
        {
            return false;
        }

        try
        {
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(HeartbeatTimeout);
            string identity = await _transport.QueryAsync(Th2690Commands.IdentityQuery, HeartbeatTimeout, cts.Token)
                .ConfigureAwait(false);
            return Th2690Identity.TryParse(identity, out _);
        }
        catch (OperationCanceledException)
        {
            AppendLog(HardwareLogLevel.Warn, "TH2690 heartbeat probe cancelled or timed out.");
            return false;
        }
        catch (Exception ex)
        {
            AppendLog(HardwareLogLevel.Warn, $"TH2690 heartbeat probe failed: {ex.Message}");
            return false;
        }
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
    }

    private void OnTransportConnectionLost(object? sender, IOException e)
    {
        AppendLog(HardwareLogLevel.Error, $"TH2690 communication lost: {e.Message}; device enters fault state and never restarts a test.");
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
