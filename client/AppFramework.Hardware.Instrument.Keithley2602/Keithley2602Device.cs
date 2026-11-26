using System.Text;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.Keithley2602;

/// <summary>
/// Keithley 2602 RS-232 TSP 设备。连接仅执行 *IDN? 握手并立即关闭 SMUA/SMUB 输出；
/// 不查询或设置电压、电流等未知状态。运行期断线进入仓库现有故障态 Error，绝不自动重新输出。
/// </summary>
public sealed class Keithley2602Device : HardwareDeviceBase, IInstrumentDevice, IInstrumentHeartbeatControl
{
    internal const string SmuaOutputOff = "smua.source.output=smua.OUTPUT_OFF";
    internal const string SmubOutputOff = "smub.source.output=smub.OUTPUT_OFF";
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SafetyShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly Keithley2602Transport _transport;
    private readonly Keithley2602ConnectionOptions _options;
    private readonly SemaphoreSlim _safetyGate = new(1, 1);
    private int _heartbeatSuppressCount;

    public Keithley2602Device(string name, Keithley2602ConnectionOptions options)
        : base(name, HardwareDeviceTypes.Keithley2602, "HSW_PluginKeithley2602", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = new Keithley2602Transport(_options.CommandTimeout);
        SubscribeTransport();
    }

    internal Keithley2602Device(string name, Keithley2602ConnectionOptions options, Keithley2602Transport transport)
        : base(name, HardwareDeviceTypes.Keithley2602, "HSW_PluginKeithley2602", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        SubscribeTransport();
    }

    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
        => _transport.QueryAsync(command, _options.ResponseTimeout, cancellationToken);

    public Task SendAsync(string command, CancellationToken cancellationToken = default)
        => _transport.SendAsync(command, cancellationToken);

    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        if (!_transport.IsOpen)
        {
            await _transport.OpenAsync(_options, cancellationToken).ConfigureAwait(false);
        }
        try
        {
            string identity = await _transport.QueryAsync("*IDN?", _options.HandshakeTimeout, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(identity)) throw new InvalidOperationException("*IDN? 返回空标识");
            AppendLog(HardwareLogLevel.Info, $"仪器握手成功：{identity}");
            await SendOutputOffAsync(cancellationToken).ConfigureAwait(false);
            AppendLog(HardwareLogLevel.Info, "安全握手完成：SMUA/SMUB 输出已关闭；未设置任何源电压/电流");
            return true;
        }
        catch
        {
            await SafeOutputOffAsync(CancellationToken.None).ConfigureAwait(false);
            await _transport.CloseAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected override async Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        // 安全关闭优先于调用方取消：最多等待 SafetyShutdownTimeout，然后强制释放串口。
        await SafeOutputOffAsync(CancellationToken.None).ConfigureAwait(false);
        await _transport.CloseAsync().ConfigureAwait(false);
    }

    public IDisposable SuppressHeartbeat()
    {
        if (Interlocked.Increment(ref _heartbeatSuppressCount) == 1)
        {
            AppendLog(HardwareLogLevel.Info, "心跳探测已挂起");
        }
        return new HeartbeatLease(this);
    }

    protected override async Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _heartbeatSuppressCount) > 0) return true;
        if (State != HardwareConnectionState.Connected) return false;
        try
        {
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(HeartbeatTimeout);
            string identity = await _transport.QueryAsync("*IDN?", HeartbeatTimeout, cts.Token).ConfigureAwait(false);
            return !string.IsNullOrWhiteSpace(identity);
        }
        catch (OperationCanceledException)
        {
            AppendLog(HardwareLogLevel.Warn, "心跳探测取消或超时");
            return false;
        }
        catch (Exception ex)
        {
            AppendLog(HardwareLogLevel.Warn, $"心跳探测失败：{ex.Message}");
            return false;
        }
    }

    private async Task SendOutputOffAsync(CancellationToken cancellationToken)
    {
        List<Exception> failures = [];
        foreach (string command in new[] { SmuaOutputOff, SmubOutputOff })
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
                // 一个通道写失败也必须继续尝试另一个通道。
                failures.Add(ex);
            }
        }
        if (failures.Count > 0)
        {
            throw new InvalidOperationException("SMUA/SMUB 输出关闭命令未全部写入", failures[0]);
        }
    }

    private async Task SafeOutputOffAsync(CancellationToken cancellationToken)
    {
        await _safetyGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!_transport.CanAttemptSafetyWrite) return;
            foreach ((string command, string channel) in new[]
            {
                (SmuaOutputOff, "SMUA"),
                (SmubOutputOff, "SMUB")
            })
            {
                using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(SafetyShutdownTimeout);
                try
                {
                    await _transport.SendSafetyCommandAsync(command, cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppendLog(HardwareLogLevel.Error, $"{channel} 安全关闭输出失败：{ex.Message}；请现场确认放电与硬件联锁");
                }
            }
        }
        finally
        {
            _safetyGate.Release();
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

    private void OnTransportTrace(object? sender, SerialTraceEventArgs e)
    {
        string direction = e.Direction == SerialTraceDirection.Transmit ? "TX" : "RX";
        string text = Encoding.ASCII.GetString(e.Data);
        string hex = Convert.ToHexString(e.Data);
        AppendLog(HardwareLogLevel.Info, $"[{direction}] text=\"{Escape(text)}\" hex={hex}");
    }

    private void OnTransportConnectionLost(object? sender, IOException e)
    {
        AppendLog(HardwareLogLevel.Error, $"串口通讯中断：{e.Message}；设备进入故障态，不会自动重新输出");
        SetState(HardwareConnectionState.Error);
        _ = SafeShutdownAfterConnectionLossAsync();
    }

    private async Task SafeShutdownAfterConnectionLossAsync()
    {
        try
        {
            await SafeOutputOffAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await _transport.CloseAsync().ConfigureAwait(false);
        }
    }

    private static string Escape(string value) => value
        .Replace("\\", "\\\\")
        .Replace("\r", "\\r")
        .Replace("\n", "\\n")
        .Replace("\0", "\\0");

    protected override void Dispose(bool disposing)
    {
        if (!disposing) return;
        _transport.DataReceived -= OnTransportDataReceived;
        _transport.Trace -= OnTransportTrace;
        _transport.ConnectionLost -= OnTransportConnectionLost;
        if (State == HardwareConnectionState.Connected)
        {
            SafeOutputOffAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        _transport.Dispose();
    }

    private sealed class HeartbeatLease(Keithley2602Device device) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            if (Interlocked.Decrement(ref device._heartbeatSuppressCount) == 0)
            {
                device.AppendLog(HardwareLogLevel.Info, "心跳探测挂起已解除");
            }
        }
    }
}
