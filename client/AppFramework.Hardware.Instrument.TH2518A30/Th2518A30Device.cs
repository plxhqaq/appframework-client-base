// ============================================================================
//  文件：Th2518A30Device.cs
//  说明：TH2518A-30 直流电阻测试仪设备实现。接入标准硬件设备生命周期，
//        TCP 连接后仅以 *IDN? 做 5s 连通性握手；常规心跳以 *IDN? 探测，
//        超时 3s。测试流程忙期可通过 IInstrumentHeartbeatControl 挂起探测。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2518A30;

/// <summary>TH2518A-30 TCP SCPI 仪器设备。</summary>
public sealed class Th2518A30Device : HardwareDeviceBase, IInstrumentDevice, IInstrumentHeartbeatControl, IInstrumentCommandSetProvider
{
    /// <summary>连接握手超时</summary>
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>心跳探测超时（统一心跳服务另有外层超时，取更短值）</summary>
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(3);

    private readonly Th2518A30Transport _transport;
    private readonly Th2518A30ConnectionOptions _options;

    /// <summary>心跳探测挂起引用计数（&gt;0 为挂起；经 Interlocked 维护）</summary>
    private int _heartbeatSuppressCount;

    /// <param name="name">实例名（全局唯一，注册表键组成部分）</param>
    /// <param name="options">TCP 连接参数</param>
    public Th2518A30Device(string name, Th2518A30ConnectionOptions options)
        : base(name, HardwareDeviceTypes.TH2518A30, "HSW_PluginTh2518A30", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _transport = new Th2518A30Transport(options.CommandFormat);
        _transport.DataReceived += OnTransportDataReceived;
        _transport.Trace += OnTransportTrace;
    }

    /// <inheritdoc />
    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    /// <inheritdoc />
    public InstrumentCommandSet CommandSet => _options.CommandFormat.CommandSet;

    /// <inheritdoc />
    public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
        => _transport.QueryAsync(command, TimeSpan.FromMilliseconds(_options.ResponseTimeoutMs), cancellationToken);

    /// <inheritdoc />
    public Task SendAsync(string command, CancellationToken cancellationToken = default)
        => _transport.SendAsync(command, cancellationToken);

    /// <inheritdoc />
    protected override async Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        await _transport.OpenAsync(_options, cancellationToken).ConfigureAwait(false);
        try
        {
            string identity = await _transport.QueryAsync("*IDN?", HandshakeTimeout, cancellationToken).ConfigureAwait(false);
            AppendLog(HardwareLogLevel.Info, $"仪器握手成功：{identity}");
            return true;
        }
        catch
        {
            await _transport.CloseAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    protected override async Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        await _transport.CloseAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IDisposable SuppressHeartbeat()
    {
        int prior = Interlocked.Increment(ref _heartbeatSuppressCount);
        if (prior == 1)
        {
            AppendLog(HardwareLogLevel.Info, "心跳探测已挂起（测试流程中仪表不响应探测指令）");
        }
        return new HeartbeatLease(this);
    }

    /// <summary>挂起释放租约：幂等释放，最后一层释放后恢复常规探测</summary>
    private sealed class HeartbeatLease(Th2518A30Device device) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return; // 同一租约重复释放作废，防止计数减成负数
            }
            if (Interlocked.Decrement(ref device._heartbeatSuppressCount) == 0)
            {
                device.AppendLog(HardwareLogLevel.Info, "心跳探测挂起已解除");
            }
        }
    }

    /// <inheritdoc />
    protected override async Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
    {
        // 挂起期间直接判活，不发命令，也不占用传输层查询等待槽。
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
            using CancellationTokenSource probeCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeCts.CancelAfter(HeartbeatTimeout);
            string identity = await _transport.QueryAsync("*IDN?", HeartbeatTimeout, probeCts.Token).ConfigureAwait(false);
            return !string.IsNullOrWhiteSpace(identity);
        }
        catch (OperationCanceledException)
        {
            AppendLog(HardwareLogLevel.Warn, $"心跳探测超时（{HeartbeatTimeout.TotalSeconds:0.#}s）：*IDN? 未响应");
            return false;
        }
        catch (Exception ex)
        {
            AppendLog(HardwareLogLevel.Warn, $"心跳探测失败：{ex.Message}");
            return false;
        }
    }

    private void OnTransportDataReceived(object? sender, InstrumentDataReceivedEventArgs e)
    {
        TouchDataReceived();
        DataReceived?.Invoke(this, e);
    }

    private void OnTransportTrace(object? sender, Th2518A30TraceEventArgs e)
    {
        string direction = e.Direction == Th2518A30TraceDirection.Transmit ? "TX" : "RX";
        string text = System.Text.Encoding.ASCII.GetString(e.Data);
        string hex = Convert.ToHexString(e.Data);
        AppendLog(HardwareLogLevel.Info, $"[{direction}] text=\"{Escape(text)}\" hex={hex}");
    }

    private static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace("\0", "\\0", StringComparison.Ordinal);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _transport.DataReceived -= OnTransportDataReceived;
            _transport.Trace -= OnTransportTrace;
            _transport.Dispose();
        }
        base.Dispose(disposing);
    }
}
