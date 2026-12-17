using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.LcrSerial;

/// <summary>
/// 通用串口 SCPI/命令式 LCR。驱动只负责 *IDN? 握手和原样命令收发；
/// Setup/Query 命令必须来自测试档案，不包含任何未确认型号的私有指令。
/// </summary>
public sealed class LcrSerialDevice : HardwareDeviceBase, IInstrumentDevice, IInstrumentHeartbeatControl, IInstrumentCommandSetProvider
{
    private readonly LcrSerialTransport _transport;
    private readonly LcrSerialConnectionOptions _options;
    private int _heartbeatSuppressCount;

    public LcrSerialDevice(string name, LcrSerialConnectionOptions options)
        : base(name, HardwareDeviceTypes.LcrSerial, "HSW_PluginLcrSerial", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = new LcrSerialTransport(_options.CommandTimeout, _options.CommandFormat);
        SubscribeTransport();
    }

    internal LcrSerialDevice(string name, LcrSerialConnectionOptions options, LcrSerialTransport transport)
        : base(name, HardwareDeviceTypes.LcrSerial, "HSW_PluginLcrSerial", HardwareCategory.Instrument)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        SubscribeTransport();
    }

    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived;

    public override HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.None;

    public InstrumentCommandSet CommandSet => _options.CommandFormat.CommandSet;

    public async Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
    {
        try
        {
            string response = await _transport.QueryAsync(command, _options.ResponseTimeout, cancellationToken).ConfigureAwait(false);
            MarkResponseReceivedOnline();
            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && IsLinkLost(ex))
        {
            MarkNoResponseOffline(ex.Message);
            throw;
        }
    }

    public async Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        try
        {
            await _transport.SendAsync(command, cancellationToken).ConfigureAwait(false);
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
              && (ex.Message.Contains("断开", StringComparison.Ordinal)
                  || ex.Message.Contains("关闭", StringComparison.Ordinal)
                  || ex.Message.Contains("未连接", StringComparison.Ordinal));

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
            AppendLog(HardwareLogLevel.Info, $"仪器握手成功：{identity}；具体 Setup/Query 命令由测试档案确认");
            return true;
        }
        catch
        {
            await _transport.CloseAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
        => _transport.CloseAsync();

    public IDisposable SuppressHeartbeat()
    {
        if (Interlocked.Increment(ref _heartbeatSuppressCount) == 1)
        {
            AppendLog(HardwareLogLevel.Info, "心跳探测已挂起");
        }
        return new HeartbeatLease(this);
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
        string text = System.Text.Encoding.ASCII.GetString(e.Data);
        string hex = Convert.ToHexString(e.Data);
        AppendLog(HardwareLogLevel.Info, $"[{direction}] text=\"{Escape(text)}\" hex={hex}");
        if (e.Direction == SerialTraceDirection.Receive && e.Data.Length > 0)
        {
            MarkResponseReceivedOnline();
        }
    }

    private void OnTransportConnectionLost(object? sender, IOException e)
    {
        AppendLog(HardwareLogLevel.Error, $"串口通讯中断：{e.Message}；设备进入故障态，需人工确认后重新连接");
        MarkNoResponseOffline(e.Message);
        SetState(HardwareConnectionState.Error);
        _ = _transport.CloseAsync();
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
        _transport.Dispose();
    }

    private sealed class HeartbeatLease(LcrSerialDevice device) : IDisposable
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
