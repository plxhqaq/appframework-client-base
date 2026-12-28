// ============================================================================
//  文件：FakeServoPressTransport.cs
//  说明：单元测试用假压机传输：内存寄存器 + 块读写日志 + 可注入失败；实现 IServoPressTransport。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.ServoPress;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class FakeServoPressTransport : IServoPressTransport
{
    private readonly object _gate = new();

    public Dictionary<int, ushort> Registers { get; } = [];
    public List<(int Start, int Count)> ReadBlockLog { get; } = [];
    public List<(int Start, ushort[] Values)> WriteBlockLog { get; } = [];
    public int FailReadCount { get; set; }
    public bool FailWrites { get; set; }
    public bool Connected { get; set; } = true;
    public int ResponseDelayMs { get; set; }
    public Action<int, ushort[]>? AfterWrite { get; set; }
    public int AppliedResponseTimeoutMs { get; private set; } = 300;
    public int AppliedRetryCount { get; private set; } = 2;

    public FakeServoPressTransport()
    {
    }

    public FakeServoPressTransport WithRegisters(int start, params ushort[] values)
    {
        for (int i = 0; i < values.Length; i++) Registers[start + i] = values[i];
        return this;
    }

    public ushort GetRegister(int address) => Registers.TryGetValue(address, out ushort v) ? v : (ushort)0;

    public int GetInt32(int address)
    {
        uint raw = (uint)GetRegister(address) | ((uint)GetRegister(address + 1) << 16);
        return unchecked((int)raw);
    }

    public void SetRegister(int address, ushort value) => Registers[address] = value;

    public void SetInt32(int address, int value)
    {
        uint raw = unchecked((uint)value);
        Registers[address] = (ushort)(raw & 0xFFFF);
        Registers[address + 1] = (ushort)(raw >> 16);
    }

    public string Name => "FakeServoPress";
    public string TypeId => "XinjeHpfServoPress";
    public string DisplayTypeKey => "HSW_PluginXinjeHpfServoPress";
    public HardwareCategory Category => HardwareCategory.ServoPress;
    public HardwareConnectionState State => Connected ? HardwareConnectionState.Connected : HardwareConnectionState.Disconnected;
    public bool IsConnected => Connected;
    public DateTimeOffset? ConnectedAt => DateTimeOffset.Now;
    public DateTimeOffset? LastDisconnectedAt => null;
    public DateTimeOffset? LastHeartbeatOkAt => DateTimeOffset.Now;
    public bool AutoStart { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public int ReconnectIntervalSeconds { get; set; }
    public HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.ActiveProbe;
    public IHardwareAddressProvider? CommAddresses => null;
    public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => [];
    public IReadOnlyList<HardwareLogEntry> LogEntries => [];
    public event EventHandler<HardwareStateChangedEventArgs>? StateChanged { add { } remove { } }
    public event EventHandler<HardwareLogEntry>? LogAppended { add { } remove { } }

    public Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default) => Task.FromResult(Connected);
    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) { Connected = true; return Task.FromResult(true); }
    public Task DisconnectAsync(CancellationToken cancellationToken = default) { Connected = false; return Task.CompletedTask; }
    public void Dispose() { }

    public async Task<ushort[]> ReadHoldingRegistersAsync(
        int startRegister, int count, ServoPressRequestPriority priority = ServoPressRequestPriority.Normal, CancellationToken cancellationToken = default)
    {
        if (ResponseDelayMs > 0) await Task.Delay(ResponseDelayMs, cancellationToken).ConfigureAwait(false);
        if (!Connected) throw new InvalidOperationException("压机未连接");
        lock (_gate)
        {
            if (FailReadCount > 0)
            {
                FailReadCount--;
                throw new TimeoutException("模拟读取超时");
            }
            ReadBlockLog.Add((startRegister, count));
            ushort[] values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = Registers.TryGetValue(startRegister + i, out ushort v) ? v : (ushort)0;
            }
            return values;
        }
    }

    public Task WriteHoldingRegistersAsync(
        int startRegister, IReadOnlyList<ushort> values, ServoPressRequestPriority priority = ServoPressRequestPriority.High, CancellationToken cancellationToken = default)
    {
        if (!Connected) throw new InvalidOperationException("压机未连接");
        if (FailWrites) throw new InvalidOperationException("模拟写入失败");
        lock (_gate)
        {
            ushort[] copy = [.. values];
            WriteBlockLog.Add((startRegister, copy));
            for (int i = 0; i < copy.Length; i++) Registers[startRegister + i] = copy[i];
            AfterWrite?.Invoke(startRegister, copy);
        }
        return Task.CompletedTask;
    }

    public async Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
    {
        int reg = int.Parse(address);
        Type type = typeof(T);
        if (type == typeof(ushort)) return (T)(object)(await ReadHoldingRegistersAsync(reg, 1, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false))[0];
        if (type == typeof(short)) return (T)(object)unchecked((short)(await ReadHoldingRegistersAsync(reg, 1, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false))[0]);
        if (type == typeof(int))
        {
            ushort[] v = await ReadHoldingRegistersAsync(reg, 2, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false);
            return (T)(object)unchecked((int)((uint)v[0] | ((uint)v[1] << 16)));
        }
        if (type == typeof(uint))
        {
            ushort[] v = await ReadHoldingRegistersAsync(reg, 2, ServoPressRequestPriority.Normal, cancellationToken).ConfigureAwait(false);
            return (T)(object)((uint)v[0] | ((uint)v[1] << 16));
        }
        throw new NotSupportedException(type.Name);
    }

    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
    {
        int reg = int.Parse(address);
        if (value is short s) return WriteHoldingRegistersAsync(reg, [unchecked((ushort)s)], ServoPressRequestPriority.High, cancellationToken);
        if (value is ushort u) return WriteHoldingRegistersAsync(reg, [u], ServoPressRequestPriority.High, cancellationToken);
        if (value is int i)
        {
            uint raw = unchecked((uint)i);
            return WriteHoldingRegistersAsync(reg, [(ushort)(raw & 0xFFFF), (ushort)(raw >> 16)], ServoPressRequestPriority.High, cancellationToken);
        }
        throw new NotSupportedException(typeof(T).Name);
    }

    public async Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
    {
        Dictionary<string, object> result = [];
        foreach (string address in addresses)
        {
            try { result[address] = await ReadAsync<ushort>(address, cancellationToken).ConfigureAwait(false); }
            catch { }
        }
        return result;
    }

    public Task<ServoPressLinkStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ServoPressLinkStatistics.Empty);

    public void ApplyTimingOptions(int responseTimeoutMs, int retryCount)
    {
        AppliedResponseTimeoutMs = responseTimeoutMs;
        AppliedRetryCount = retryCount;
    }
}


/// <summary>测试用假压机设备（包装 FakeServoPressTransport 供参数面板读写测试）。</summary>
public sealed class FakeServoPressDevice : IServoPressDevice
{
    public FakeServoPressDevice(FakeServoPressTransport transport, string name = "Press1")
    {
        Transport = transport;
        Name = name;
    }

    public IServoPressTransport Transport { get; }
    public string ParametersJson { get; set; } = string.Empty;
    public string Name { get; }
    public string TypeId => "XinjeHpfServoPress";
    public string DisplayTypeKey => "HSW_PluginXinjeHpfServoPress";
    public HardwareCategory Category => HardwareCategory.ServoPress;
    public HardwareConnectionState State => HardwareConnectionState.Connected;
    public DateTimeOffset? ConnectedAt => DateTimeOffset.Now;
    public DateTimeOffset? LastDisconnectedAt => null;
    public DateTimeOffset? LastHeartbeatOkAt => DateTimeOffset.Now;
    public bool AutoStart { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public int ReconnectIntervalSeconds { get; set; }
    public HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.ActiveProbe;
    public IHardwareAddressProvider? CommAddresses => null;
    public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => [];
    public IReadOnlyList<HardwareLogEntry> LogEntries => [];
    public event EventHandler<HardwareStateChangedEventArgs>? StateChanged { add { } remove { } }
    public event EventHandler<HardwareLogEntry>? LogAppended { add { } remove { } }
    public Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public void Dispose() { }
}
