using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.RightWiperMotor.Hardware;

namespace AppFramework.Module.RightWiperMotor.Tests;

internal sealed class FakePlcTransport : HardwareDeviceBase, IServoPressTransport, IPlcClient
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _readyAddresses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<object>> _readSequences = new(StringComparer.Ordinal);

    public FakePlcTransport() : base("FakePlc", "Fake", "Fake", HardwareCategory.Plc)
    {
    }

    public bool IsConnected => State == HardwareConnectionState.Connected;

    public List<(string Address, object Value)> Writes { get; } = [];

    public List<string> Reads { get; } = [];

    /// <summary>按地址动态给读值（返回 null 走默认值/序列）；用于模拟反馈迟迟不到等现场时序。</summary>
    public Func<string, object?>? ReadOverride { get; set; }

    /// <summary>异步动态读值（返回 null 走默认值/序列）；用于模拟读值被其他并发流程释放的时序。</summary>
    public Func<string, Task<object?>>? ReadOverrideAsync { get; set; }

    /// <summary>每次写入后的观察钩子（参数为地址与值）。</summary>
    public Action<string, object>? Written { get; set; }

    public void Set(string address, object value) => _values[address] = value;

    public void SetReady(string address)
    {
        _readyAddresses.Add(address);
        _values[address] = (ushort)1;
    }

    /// <summary>按顺序返回多次读值（读空后回退到 <see cref="Set"/> 的固定值）。</summary>
    public void EnqueueRead(string address, params object[] values)
    {
        if (!_readSequences.TryGetValue(address, out Queue<object>? queue))
        {
            queue = new Queue<object>();
            _readSequences[address] = queue;
        }

        foreach (object value in values)
        {
            queue.Enqueue(value);
        }
    }

    protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
        => Task.FromResult(true);

    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
        => Task.CompletedTask;

    public async Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Reads.Add(address);
        if (ReadOverrideAsync is { } readOverrideAsync
            && await readOverrideAsync(address).ConfigureAwait(false) is { } asyncValue)
        {
            return (T)asyncValue;
        }

        if (ReadOverride?.Invoke(address) is { } overrideValue)
        {
            return (T)overrideValue;
        }

        if (_readSequences.TryGetValue(address, out Queue<object>? sequence) && sequence.Count > 0)
        {
            return (T)sequence.Dequeue();
        }

        object value = _readyAddresses.Contains(address)
            ? (object)(ushort)1
            : _values.TryGetValue(address, out object? stored) ? stored : default(T)!;
        return (T)value;
    }

    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Writes.Add((address, value!));
        _values[address] = value!;
        Written?.Invoke(address, value!);
        return Task.CompletedTask;
    }

    public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
        => Task.FromResult(new bool[count]);

    public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
        => Task.FromResult((ushort)0);

    public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
        => Task.FromResult((ushort)0);

    public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, object> result = new(StringComparer.Ordinal);
        foreach (string address in addresses)
        {
            if (_values.TryGetValue(address, out object? value))
            {
                result[address] = value;
            }
        }

        return Task.FromResult<IReadOnlyDictionary<string, object>>(result);
    }
}

internal sealed class FakeBoardClient : IBoardCommunicationClient
{
    private readonly Dictionary<AdbDjiRegister, Queue<int>> _reads = new();
    private readonly Dictionary<AdbDjiRegister, Queue<int>> _writeResults = new();

    public FakeBoardClient()
    {
        foreach (AdbDjiRegister register in Enum.GetValues<AdbDjiRegister>())
        {
            _reads[register] = new Queue<int>();
            _writeResults[register] = new Queue<int>();
        }
    }

    public List<(AdbDjiRegister Register, int Value)> Writes { get; } = [];

    public List<AdbDjiRegister> Reads { get; } = [];

    public TimeSpan CommandInterval { get; set; } = TimeSpan.Zero;

    /// <summary>每次写入后的观察钩子（参数为寄存器与值）。</summary>
    public Action<AdbDjiRegister, int>? Written { get; set; }

    public bool ConnectResult { get; set; } = true;

    public bool ThrowOnEmptyRead { get; set; }

    /// <summary>读取该寄存器时无限阻塞直到取消（模拟 ADB 链路滞留、命令迟迟不返回）。</summary>
    public AdbDjiRegister? BlockReadRegister { get; set; }

    public void EnqueueRead(AdbDjiRegister register, params int[] values)
    {
        foreach (int value in values)
        {
            _reads[register].Enqueue(value);
        }
    }

    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(ConnectResult);

    public async Task<int> ReadInt32Async(AdbDjiRegister register, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Reads.Add(register);
        if (BlockReadRegister == register)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (_reads[register].Count == 0)
        {
            if (ThrowOnEmptyRead)
            {
                throw new InvalidOperationException("Fake board read failed");
            }

            return 0;
        }

        return _reads[register].Dequeue();
    }

    public Task WriteInt32Async(AdbDjiRegister register, int value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Writes.Add((register, value));
        Written?.Invoke(register, value);
        return Task.CompletedTask;
    }
}
