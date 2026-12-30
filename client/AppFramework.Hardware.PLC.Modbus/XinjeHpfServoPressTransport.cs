// ============================================================================
//  文件：XinjeHpfServoPressTransport.cs
//  说明：信捷 HPF 伺服压机专用 Modbus-RTU 传输（直接串口帧引擎 + 优先级调度）。
//        与通用 ModbusRtuPlcClient 的区别：
//          · 不做每次调用 Task.Run/全局锁 + HSL 20ms 发送静默；
//          · 支持连续块读（0x03/最多125寄存器）与块写（0x06/0x10），快照一次事务完成；
//          · 单后台工作线程独占串口，按优先级队列执行（写命令可插队到读之间）；
//          · 读事务幂等重试，写命令不盲目重发；失败计数/日志/RTT 统计供调试页展示；
//          · 数据字序：32 位“低字在前、高字在后”（寄存器表口径）。
// ============================================================================

using System.Diagnostics;
using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.ServoPress;
using HslCommunication.Core;

namespace AppFramework.Hardware.PLC.Modbus;

/// <summary>压机串口连接参数（从 ServoPressInstanceConfig.Settings 解析）。</summary>
public sealed class XinjeHpfServoPressOptions
{
    public string Name { get; set; } = "ServoPress1";
    public string PortName { get; set; } = "COM1";
    public int BaudRate { get; set; } = 115200;
    public int DataBits { get; set; } = 8;
    public Parity Parity { get; set; } = Parity.Even;
    public StopBits StopBits { get; set; } = StopBits.One;
    public byte Station { get; set; } = 1;
    public int ResponseTimeoutMs { get; set; } = 300;
    public int RetryCount { get; set; } = 2;
    public string InterfaceType { get; set; } = "RS485";
    public bool SecondaryPortEnabled { get; set; }
    public string SecondaryInterfaceType { get; set; } = "RS232";
    public string SecondaryPortName { get; set; } = "COM2";
    public bool RtsEnable { get; set; }

    public static XinjeHpfServoPressOptions FromSettings(string name, IReadOnlyDictionary<string, string>? settings)
    {
        XinjeHpfServoPressOptions o = new() { Name = string.IsNullOrWhiteSpace(name) ? "ServoPress1" : name };
        if (settings is null) return o;
        if (settings.TryGetValue("PortName", out string? port) && !string.IsNullOrWhiteSpace(port)) o.PortName = port.Trim();
        if (settings.TryGetValue("BaudRate", out string? baud) && int.TryParse(baud, out int b) && b > 0) o.BaudRate = b;
        if (settings.TryGetValue("DataBits", out string? db) && int.TryParse(db, out int d) && d is 7 or 8) o.DataBits = d;
        if (settings.TryGetValue("Parity", out string? parity)) o.Parity = ParseParity(parity);
        if (settings.TryGetValue("StopBits", out string? stop)) o.StopBits = ParseStopBits(stop);
        if (settings.TryGetValue("Station", out string? station) && byte.TryParse(station, out byte s)) o.Station = s;
        if (settings.TryGetValue("ReceiveTimeoutMs", out string? rt) && int.TryParse(rt, out int r) && r > 0)
        {
            o.ResponseTimeoutMs = Math.Clamp(r, 100, 2000);
        }
        if (settings.TryGetValue("RetryCount", out string? rc) && int.TryParse(rc, out int retry)) o.RetryCount = Math.Clamp(retry, 0, 5);
        if (settings.TryGetValue("RtsEnable", out string? rts) && bool.TryParse(rts, out bool rtsVal)) o.RtsEnable = rtsVal;
        if (settings.TryGetValue("InterfaceType", out string? iface) && !string.IsNullOrWhiteSpace(iface)) o.InterfaceType = iface.Trim().ToUpperInvariant();
        if (settings.TryGetValue("SecondaryPortEnabled", out string? secEnabled) && bool.TryParse(secEnabled, out bool secEnabledVal)) o.SecondaryPortEnabled = secEnabledVal;
        if (settings.TryGetValue("SecondaryInterfaceType", out string? secIface) && !string.IsNullOrWhiteSpace(secIface)) o.SecondaryInterfaceType = secIface.Trim().ToUpperInvariant();
        if (settings.TryGetValue("SecondaryPortName", out string? secPort) && !string.IsNullOrWhiteSpace(secPort)) o.SecondaryPortName = secPort.Trim();
        return o;
    }

    private static Parity ParseParity(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "N" or "NONE" => Parity.None,
        "O" or "ODD" => Parity.Odd,
        "E" or "EVEN" => Parity.Even,
        "M" or "MARK" => Parity.Mark,
        "S" or "SPACE" => Parity.Space,
        _ => Parity.Even
    };

    private static StopBits ParseStopBits(string? text) => text?.Trim() switch
    {
        "1.5" or "OnePointFive" => StopBits.OnePointFive,
        "2" or "Two" => StopBits.Two,
        _ => StopBits.One
    };
}

/// <summary>Modbus-RTU 帧编解码（公开为 internal 便于单测）。</summary>
public static class ServoPressRtuCodec
{
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    public static byte[] BuildReadHolding(byte station, ushort startAddress, ushort count)
    {
        if (count is < 1 or > 125) throw new ArgumentOutOfRangeException(nameof(count));
        byte[] frame = new byte[8];
        frame[0] = station;
        frame[1] = 0x03;
        frame[2] = (byte)(startAddress >> 8);
        frame[3] = (byte)(startAddress & 0xFF);
        frame[4] = (byte)(count >> 8);
        frame[5] = (byte)(count & 0xFF);
        ushort crc = Crc16(frame.AsSpan(0, 6));
        frame[6] = (byte)(crc & 0xFF);
        frame[7] = (byte)(crc >> 8);
        return frame;
    }

    public static byte[] BuildWriteSingle(byte station, ushort address, ushort value)
    {
        byte[] frame = new byte[8];
        frame[0] = station;
        frame[1] = 0x06;
        frame[2] = (byte)(address >> 8);
        frame[3] = (byte)(address & 0xFF);
        frame[4] = (byte)(value >> 8);
        frame[5] = (byte)(value & 0xFF);
        ushort crc = Crc16(frame.AsSpan(0, 6));
        frame[6] = (byte)(crc & 0xFF);
        frame[7] = (byte)(crc >> 8);
        return frame;
    }

    public static byte[] BuildWriteMultiple(byte station, ushort startAddress, IReadOnlyList<ushort> values)
    {
        if (values.Count is < 1 or > 123) throw new ArgumentOutOfRangeException(nameof(values));
        byte[] frame = new byte[9 + values.Count * 2];
        frame[0] = station;
        frame[1] = 0x10;
        frame[2] = (byte)(startAddress >> 8);
        frame[3] = (byte)(startAddress & 0xFF);
        frame[4] = (byte)((values.Count >> 8) & 0xFF);
        frame[5] = (byte)(values.Count & 0xFF);
        frame[6] = (byte)(values.Count * 2);
        for (int i = 0; i < values.Count; i++)
        {
            frame[7 + i * 2] = (byte)(values[i] >> 8);
            frame[8 + i * 2] = (byte)(values[i] & 0xFF);
        }
        ushort crc = Crc16(frame.AsSpan(0, frame.Length - 2));
        frame[^2] = (byte)(crc & 0xFF);
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }

    public static bool ValidateCrc(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4) return false;
        ushort expected = Crc16(frame[..^2]);
        return frame[^2] == (byte)(expected & 0xFF) && frame[^1] == (byte)(expected >> 8);
    }

    /// <summary>从 2 个连续寄存器组合 32 位（低字在前）。</summary>
    public static long CombineInt32(ushort low, ushort high, bool signed)
    {
        uint raw = (uint)low | ((uint)high << 16);
        return signed ? unchecked((int)raw) : raw;
    }

    public static (ushort Low, ushort High) Split32(long value)
    {
        uint raw = unchecked((uint)(int)value);
        return ((ushort)(raw & 0xFFFF), (ushort)(raw >> 16));
    }

    /// <summary>从 2 个连续寄存器组合 IEEE754 单精度（低字在前，与 <see cref="CombineInt32"/> 同字序）。</summary>
    public static float CombineFloat(ushort low, ushort high) =>
        BitConverter.Int32BitsToSingle(unchecked((int)((uint)low | ((uint)high << 16))));

    public static (ushort Low, ushort High) SplitFloat(float value) =>
        Split32(unchecked((uint)BitConverter.SingleToInt32Bits(value)));

    /// <summary>从 4 个连续寄存器组合 IEEE754 双精度（低字在前，与 long 分支同字序）。</summary>
    public static double CombineDouble(ReadOnlySpan<ushort> registers)
    {
        if (registers.Length != 4) throw new ArgumentException("double 需要 4 个寄存器", nameof(registers));
        uint low = (uint)registers[0] | ((uint)registers[1] << 16);
        uint high = (uint)registers[2] | ((uint)registers[3] << 16);
        return BitConverter.Int64BitsToDouble(unchecked((long)(((ulong)high << 32) | low)));
    }

    public static ushort[] SplitDouble(double value)
    {
        ulong raw = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
        ushort[] regs = new ushort[4];
        for (int i = 0; i < 4; i++)
        {
            regs[i] = (ushort)((raw >> (i * 16)) & 0xFFFF);
        }
        return regs;
    }
}

/// <summary>压机专用 Modbus-RTU 传输。</summary>
public sealed class XinjeHpfServoPressTransport : HardwareDeviceBase, IServoPressTransport
{
    private interface IPendingRequest
    {
        ServoPressRequestPriority Priority { get; }
        Task ExecuteAsync(SerialPort port, XinjeHpfServoPressOptions options, CancellationToken ct);
        void Cancel(Exception ex);
    }

    private sealed class PendingRequest<T> : IPendingRequest
    {
        private readonly Func<SerialPort, XinjeHpfServoPressOptions, CancellationToken, T> _operation;
        public TaskCompletionSource<T> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ServoPressRequestPriority Priority { get; }
        public PendingRequest(ServoPressRequestPriority priority, Func<SerialPort, XinjeHpfServoPressOptions, CancellationToken, T> operation)
        {
            Priority = priority;
            _operation = operation;
        }
        public Task ExecuteAsync(SerialPort port, XinjeHpfServoPressOptions options, CancellationToken ct)
        {
            try
            {
                T result = _operation(port, options, ct);
                Tcs.TrySetResult(result);
            }
            catch (OperationCanceledException ex)
            {
                Tcs.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                Tcs.TrySetException(ex);
            }
            return Task.CompletedTask;
        }
        public void Cancel(Exception ex) => Tcs.TrySetException(ex);
    }

    private readonly XinjeHpfServoPressOptions _options;
    private readonly object _queueLock = new();
    private readonly PriorityQueue<IPendingRequest, (int Priority, long Seq)> _queue = new();
    private readonly SemaphoreSlim _queueSignal = new(0);
    private readonly object _portLock = new();
    private SerialPort? _port;
    private CancellationTokenSource? _workerCts;
    private Task? _workerTask;
    private long _sequence;
    private long _completed;
    private long _timeouts;
    private long _crcErrors;
    private long _retries;
    private long _lastRttMicroseconds;
    private long _avgRttMicroseconds;
    private DateTimeOffset? _lastSuccess;
    private volatile bool _disposed;

    public XinjeHpfServoPressTransport(XinjeHpfServoPressOptions options)
        : base(options.Name, HardwareDeviceTypes.XinjeHpfServoPress, "HSW_PluginXinjeHpfServoPress", HardwareCategory.ServoPress)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        AutoStart = true;
        AutoReconnect = true;
        SetConfigurationSnapshot(
        [
            new HardwareConfigItem { Label = "串口", Value = options.PortName },
            new HardwareConfigItem { Label = "波特率", Value = options.BaudRate.ToString() },
            new HardwareConfigItem { Label = "校验位", Value = options.Parity.ToString() },
            new HardwareConfigItem { Label = "站号", Value = options.Station.ToString() },
            new HardwareConfigItem { Label = "接口类型", Value = options.InterfaceType },
        ]);
    }

    public bool IsConnected => State == HardwareConnectionState.Connected;
    public override HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.ActiveProbe;
    public IHardwareAddressProvider? CommAddresses => null;

    protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            StartWorker();
            // 探活：读取监控区前 2 个寄存器（使能状态 + 状态码），一次事务验证链路
            _ = ReadHoldingRegistersAsync(ServoPressPlcAddressesStart(), 2, ServoPressRequestPriority.High, cancellationToken)
                .GetAwaiter().GetResult();
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            AppendLog(HardwareLogLevel.Error, $"压机连接失败：{ex.Message}");
            try { StopWorker(); } catch { }
            return Task.FromResult(false);
        }
    }

    private static int ServoPressPlcAddressesStart() => 5376;

    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
    {
        StopWorker();
        return Task.CompletedTask;
    }

    protected override Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
    {
        return ProbeCoreAsync(cancellationToken);
    }

    private async Task<bool> ProbeCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            ushort[] values = await ReadHoldingRegistersAsync(5376, 2, ServoPressRequestPriority.High, cancellationToken).ConfigureAwait(false);
            return values.Length >= 2;
        }
        catch
        {
            return false;
        }
    }

    private void StartWorker()
    {
        lock (_portLock)
        {
            if (_workerTask is { IsCompleted: false }) return;
            _workerCts?.Dispose();
            _workerCts = new CancellationTokenSource();
            CancellationToken token = _workerCts.Token;
            _workerTask = Task.Factory.StartNew(
                () => WorkerLoopAsync(token),
                token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap();
        }
    }

    private void StopWorker()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_portLock)
        {
            cts = _workerCts;
            task = _workerTask;
            _workerCts = null;
            _workerTask = null;
        }

        try { cts?.Cancel(); } catch { }
        try { task?.Wait(500); } catch { }
        cts?.Dispose();
        ClosePort();
        while (_queue.TryDequeue(out IPendingRequest? pending, out _))
        {
            pending.Cancel(new InvalidOperationException("压机传输已断开"));
        }
    }

    private void ClosePort()
    {
        lock (_portLock)
        {
            try { _port?.Close(); } catch { }
            try { _port?.Dispose(); } catch { }
            _port = null;
        }
    }

    private SerialPort EnsurePort()
    {
        lock (_portLock)
        {
            if (_port is { IsOpen: true }) return _port;
            try { _port?.Dispose(); } catch { }
            SerialPort port = new(_options.PortName, _options.BaudRate, _options.Parity, _options.DataBits, _options.StopBits)
            {
                ReadTimeout = Math.Max(50, _options.ResponseTimeoutMs),
                WriteTimeout = Math.Max(200, _options.ResponseTimeoutMs),
                RtsEnable = _options.RtsEnable,
                DtrEnable = false,
                Handshake = Handshake.None,
                ReadBufferSize = 4096,
                WriteBufferSize = 2048,
            };
            port.Open();
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
            _port = port;
            return port;
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _queueSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }

            while (!ct.IsCancellationRequested)
            {
                IPendingRequest? request;
                lock (_queueLock)
                {
                    _queue.TryDequeue(out request, out _);
                }
                if (request is null) break;
                try
                {
                    SerialPort port = EnsurePort();
                    await request.ExecuteAsync(port, _options, ct).ConfigureAwait(false);
                    SetState(HardwareConnectionState.Connected);
                    _lastSuccess = DateTimeOffset.Now;
                }
                catch (OperationCanceledException)
                {
                    request.Cancel(new OperationCanceledException(ct));
                }
                catch (Exception ex)
                {
                    request.Cancel(ex);
                    AppendLog(HardwareLogLevel.Warn, $"压机通讯失败：{ex.Message}");
                    SetState(HardwareConnectionState.Error);
                    ClosePort();
                }
            }
        }
    }

    private Task<T> EnqueueAsync<T>(ServoPressRequestPriority priority, Func<SerialPort, XinjeHpfServoPressOptions, CancellationToken, T> operation, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        if (State is HardwareConnectionState.Disconnected or HardwareConnectionState.Error)
        {
            // 允许自愈：启动 worker 并尝试打开串口
            StartWorker();
        }

        PendingRequest<T> request = new(priority, operation);
        lock (_queueLock)
        {
            _queue.Enqueue(request, ((int)priority, ++_sequence));
        }
        _queueSignal.Release();
        return request.Tcs.Task.WaitAsync(cancellationToken);
    }

    // ---- 块读写（核心） ----

    public Task<ushort[]> ReadHoldingRegistersAsync(
        int startRegister, int count, ServoPressRequestPriority priority = ServoPressRequestPriority.Normal, CancellationToken cancellationToken = default)
    {
        if (count is < 1 or > 125) throw new ArgumentOutOfRangeException(nameof(count));
        if (startRegister is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(startRegister));
        return EnqueueAsync(priority, (port, options, ct) => ExecuteReadBlock(port, options, (ushort)startRegister, (ushort)count, ct), cancellationToken);
    }

    public Task WriteHoldingRegistersAsync(
        int startRegister, IReadOnlyList<ushort> values, ServoPressRequestPriority priority = ServoPressRequestPriority.High, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count is < 1 or > 123) throw new ArgumentOutOfRangeException(nameof(values));
        if (startRegister is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(startRegister));
        ushort[] copy = [.. values];
        return EnqueueAsync(priority, (port, options, ct) =>
        {
            long started = Stopwatch.GetTimestamp();
            ExecuteWriteBlock(port, options, (ushort)startRegister, copy, ct);
            RecordRtt(started);
            return true;
        }, cancellationToken);
    }

    private ushort[] ExecuteReadBlock(SerialPort port, XinjeHpfServoPressOptions options, ushort start, ushort count, CancellationToken ct)
    {
        Exception? last = null;
        int attempts = Math.Max(1, options.RetryCount + 1);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (attempt > 0) Interlocked.Increment(ref _retries);
                long started = Stopwatch.GetTimestamp();
                ushort[] result = ExecuteReadOnce(port, options, start, count);
                RecordRtt(started);
                return result;
            }
            catch (TimeoutException ex)
            {
                Interlocked.Increment(ref _timeouts);
                last = ex;
            }
            catch (CrcException ex)
            {
                Interlocked.Increment(ref _crcErrors);
                last = ex;
            }
            catch (IOException ex)
            {
                last = ex;
                ClosePort();
                port = EnsurePort();
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("串口"))
            {
                last = ex;
                ClosePort();
                port = EnsurePort();
            }
        }
        throw last ?? new TimeoutException("压机串口读取失败");
    }

    private ushort[] ExecuteReadOnce(SerialPort port, XinjeHpfServoPressOptions options, ushort start, ushort count)
    {
        int readTimeout = Math.Max(50, options.ResponseTimeoutMs);
        if (port.ReadTimeout != readTimeout)
        {
            port.ReadTimeout = readTimeout;
        }
        byte[] request = ServoPressRtuCodec.BuildReadHolding(options.Station, start, count);
        port.DiscardInBuffer();
        Thread.Sleep(2);
        port.Write(request, 0, request.Length);
        byte[] header = ReadExact(port, 3);
        if (header[0] != options.Station) throw new IOException($"响应站号不匹配：{header[0]}");
        if ((header[1] & 0x80) != 0)
        {
            _ = ReadExact(port, 2);
            throw new InvalidOperationException($"Modbus 异常响应 0x{header[1]:X2} 异常码 {header[2]}");
        }
        if (header[1] != 0x03) throw new IOException($"功能码不匹配：0x{header[1]:X2}");
        int byteCount = header[2];
        if (byteCount != count * 2) throw new IOException($"返回字节数不符：{byteCount} != {count * 2}");
        byte[] rest = ReadExact(port, byteCount + 2);
        byte[] frame = new byte[3 + rest.Length];
        header.CopyTo(frame, 0);
        rest.CopyTo(frame, 3);
        if (!ServoPressRtuCodec.ValidateCrc(frame)) throw new CrcException("Modbus 响应 CRC 校验失败");
        ushort[] values = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = (ushort)((frame[3 + i * 2] << 8) | frame[4 + i * 2]);
        }
        Interlocked.Increment(ref _completed);
        return values;
    }

    private void ExecuteWriteBlock(SerialPort port, XinjeHpfServoPressOptions options, ushort start, ushort[] values, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int writeTimeout = Math.Max(200, options.ResponseTimeoutMs);
        if (port.WriteTimeout != writeTimeout)
        {
            port.WriteTimeout = writeTimeout;
        }
        byte[] request = values.Length == 1
            ? ServoPressRtuCodec.BuildWriteSingle(options.Station, start, values[0])
            : ServoPressRtuCodec.BuildWriteMultiple(options.Station, start, values);
        port.DiscardInBuffer();
        Thread.Sleep(2);
        port.Write(request, 0, request.Length);
        byte[] response = ReadExact(port, 8);
        if (!ServoPressRtuCodec.ValidateCrc(response)) throw new CrcException("Modbus 写响应 CRC 校验失败");
        if (response[0] != options.Station) throw new IOException($"写响应站号不匹配：{response[0]}");
        if ((response[1] & 0x80) != 0) throw new InvalidOperationException($"Modbus 写异常响应 0x{response[1]:X2}");
        if (response[1] is not (0x06 or 0x10)) throw new IOException($"写响应功能码不符：0x{response[1]:X2}");
        Interlocked.Increment(ref _completed);
    }

    private byte[] ReadExact(SerialPort port, int length)
    {
        byte[] buffer = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = port.Read(buffer, offset, length - offset);
            if (read <= 0) throw new TimeoutException("压机串口读取超时（无数据）");
            offset += read;
        }
        return buffer;
    }

    // ---- IServoPressTransport 泛型/离散读写 ----

    public async Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(address, out int reg) || reg is < 0 or > 65535)
        {
            throw new NotSupportedException($"专用压机传输仅支持十进制寄存器地址：{address}");
        }
        Type type = typeof(T);
        if (type == typeof(ushort)) return (T)(object)(await ReadHoldingRegistersAsync(reg, 1, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false))[0];
        if (type == typeof(short)) return (T)(object)unchecked((short)(await ReadHoldingRegistersAsync(reg, 1, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false))[0]);
        if (type == typeof(bool)) return (T)(object)((await ReadHoldingRegistersAsync(reg, 1, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false))[0] != 0);
        if (type == typeof(int))
        {
            ushort[] v = await ReadHoldingRegistersAsync(reg, 2, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false);
            return (T)(object)unchecked((int)ServoPressRtuCodec.CombineInt32(v[0], v[1], signed: false));
        }
        if (type == typeof(uint))
        {
            ushort[] v = await ReadHoldingRegistersAsync(reg, 2, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false);
            return (T)(object)(uint)ServoPressRtuCodec.CombineInt32(v[0], v[1], signed: false);
        }
        if (type == typeof(long))
        {
            ushort[] v = await ReadHoldingRegistersAsync(reg, 4, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false);
            uint low = (uint)v[0] | ((uint)v[1] << 16);
            uint high = (uint)v[2] | ((uint)v[3] << 16);
            return (T)(object)unchecked((long)(((ulong)high << 32) | low));
        }
        if (type == typeof(float))
        {
            ushort[] v = await ReadHoldingRegistersAsync(reg, 2, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false);
            return (T)(object)ServoPressRtuCodec.CombineFloat(v[0], v[1]);
        }
        if (type == typeof(double))
        {
            ushort[] v = await ReadHoldingRegistersAsync(reg, 4, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false);
            return (T)(object)ServoPressRtuCodec.CombineDouble(v);
        }
        throw new NotSupportedException($"专用压机传输不支持读取类型 {type.Name}");
    }

    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(address, out int reg) || reg is < 0 or > 65535)
        {
            throw new NotSupportedException($"专用压机传输仅支持十进制寄存器地址：{address}");
        }
        switch (value)
        {
            case ushort u:
                return WriteHoldingRegistersAsync(reg, [u], ServoPressRequestPriority.High, cancellationToken);
            case short s:
                return WriteHoldingRegistersAsync(reg, [unchecked((ushort)s)], ServoPressRequestPriority.High, cancellationToken);
            case bool b:
                return WriteHoldingRegistersAsync(reg, [b ? (ushort)1 : (ushort)0], ServoPressRequestPriority.High, cancellationToken);
            case int i:
                {
                    (ushort low, ushort high) = ServoPressRtuCodec.Split32(i);
                    return WriteHoldingRegistersAsync(reg, [low, high], ServoPressRequestPriority.High, cancellationToken);
                }
            case uint ui:
                {
                    (ushort low, ushort high) = ServoPressRtuCodec.Split32(ui);
                    return WriteHoldingRegistersAsync(reg, [low, high], ServoPressRequestPriority.High, cancellationToken);
                }
            case float f:
                {
                    (ushort low, ushort high) = ServoPressRtuCodec.SplitFloat(f);
                    return WriteHoldingRegistersAsync(reg, [low, high], ServoPressRequestPriority.High, cancellationToken);
                }
            case double d:
                return WriteHoldingRegistersAsync(reg, ServoPressRtuCodec.SplitDouble(d), ServoPressRequestPriority.High, cancellationToken);
            default:
                throw new NotSupportedException($"专用压机传输不支持写入类型 {value?.GetType().Name ?? "null"}");
        }
    }

    public async Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object> result = new(StringComparer.Ordinal);
        foreach (string address in addresses)
        {
            try
            {
                result[address] = await ReadAsync<ushort>(address, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // 单地址失败不放入结果（与接口约定一致）
            }
        }
        return result;
    }

    private void RecordRtt(long startedTimestamp)
    {
        double ms = (Stopwatch.GetTimestamp() - startedTimestamp) * 1000.0 / Stopwatch.Frequency;
        long us = (long)Math.Max(0, ms * 1000.0);
        Interlocked.Exchange(ref _lastRttMicroseconds, us);
        long current = Interlocked.Read(ref _avgRttMicroseconds);
        long next = current == 0 ? us : (long)(current * 0.8 + us * 0.2);
        Interlocked.Exchange(ref _avgRttMicroseconds, next);
    }

    public Task<ServoPressLinkStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new ServoPressLinkStatistics(
            Interlocked.Read(ref _lastRttMicroseconds) / 1000.0,
            Interlocked.Read(ref _avgRttMicroseconds) / 1000.0,
            Interlocked.Read(ref _completed),
            Interlocked.Read(ref _timeouts),
            Interlocked.Read(ref _crcErrors),
            Interlocked.Read(ref _retries),
            _lastSuccess));
    }

    public void ApplyTimingOptions(int responseTimeoutMs, int retryCount)
    {
        _options.ResponseTimeoutMs = Math.Clamp(responseTimeoutMs, 50, 2000);
        _options.RetryCount = Math.Clamp(retryCount, 0, 5);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            StopWorker();
            _queueSignal.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class CrcException(string message) : Exception(message);
}
