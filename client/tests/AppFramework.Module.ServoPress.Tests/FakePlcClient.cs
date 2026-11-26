// ============================================================================
//  文件：FakePlcClient.cs
//  说明：参数下发测试用的假 PLC 客户端（只记录写入，不连硬件）。
//        参数下发器依赖 IPlcClient 的写方法与「值未变则跳过」缓存；
//        本类把 (地址, 值) 记入 WriteLog，读方法返回默认值（下发流程不读）。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary>记录写入的假 PLC 客户端。</summary>
public sealed class FakePlcClient : IPlcClient
{
    /// <summary>地址 → 最近一次写入值（按写入顺序为 key 首次出现顺序）</summary>
    public Dictionary<string, long> Written { get; } = new(StringComparer.Ordinal);

    /// <summary>写入流水（含同地址重复写；验证脉冲类命令「先 1 后 0」）</summary>
    public List<(string Address, long Value)> WriteLog { get; } = [];

    /// <summary>写入次数（含重复写）</summary>
    public int WriteCount { get; private set; }

    /// <summary>是否让写入抛异常（验证下发器容错与关键失败上报）</summary>
    public bool FailWrites { get; set; }

    /// <inheritdoc />
    public string Name => "FakePlc";

    /// <inheritdoc />
    public string TypeId => "ModbusRtu";

    /// <inheritdoc />
    public string DisplayTypeKey => "HSW_PluginModbusRtu";

    /// <inheritdoc />
    public HardwareCategory Category => HardwareCategory.Plc;

    /// <inheritdoc />
    public HardwareConnectionState State => HardwareConnectionState.Connected;

    /// <inheritdoc />
    public bool IsConnected => true;

    /// <inheritdoc />
    public DateTimeOffset? ConnectedAt => DateTimeOffset.Now;

    /// <inheritdoc />
    public DateTimeOffset? LastDisconnectedAt => null;

    /// <inheritdoc />
    public DateTimeOffset? LastHeartbeatOkAt => DateTimeOffset.Now;

    /// <inheritdoc />
    public bool AutoStart { get; set; }

    /// <inheritdoc />
    public bool AutoReconnect { get; set; }

    /// <inheritdoc />
    public int ReconnectIntervalSeconds { get; set; }

    /// <inheritdoc />
    public HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.None;

    /// <inheritdoc />
    public IHardwareAddressProvider? CommAddresses => null;

    /// <inheritdoc />
    public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => [];

    /// <inheritdoc />
    public IReadOnlyList<HardwareLogEntry> LogEntries => [];

    /// <inheritdoc />
    public event EventHandler<HardwareStateChangedEventArgs>? StateChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event EventHandler<HardwareLogEntry>? LogAppended
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    /// <inheritdoc />
    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    /// <inheritdoc />
    public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default) =>
        Task.FromResult(default(T)!);

    /// <inheritdoc />
    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
    {
        if (FailWrites)
        {
            throw new InvalidOperationException($"写入被拒：{address}");
        }

        WriteCount++;
        long normalized = Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        Written[address] = normalized;
        WriteLog.Add((address, normalized));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default) =>
        Task.FromResult(new bool[count]);

    /// <inheritdoc />
    public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
    {
        Written[address] = value ? 1 : 0;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(
        IEnumerable<string> addresses, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, object>>(new Dictionary<string, object>(StringComparer.Ordinal));

    /// <inheritdoc />
    public Task StartJogAsync(
        string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default) =>
        Task.FromResult((ushort)1);

    /// <inheritdoc />
    public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default) =>
        Task.FromResult((ushort)0);

    /// <inheritdoc />
    public Task SetZeroPointAsync(
        string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
