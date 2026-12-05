using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Module.VirtualPosition.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 序列号校验工步（共用基类 + 上下文 IScanStepHost 钩子）回归：
/// 校验通过写扫码标志 1 并等 PLC 采集标志 11、规则不通过写扫码标志 5 回等待、超时不写 PLC。
/// 与清零检查握手测试同法：脚本化假 PLC + 记录型状态机，不驱动真实线程机。
/// </summary>
public sealed class VirtualPositionSequenceCheckStateTests
{
    /// <summary>按脚本返回采集标志的假 PLC：脚本耗尽后重复最后一个值；记录所有写入。</summary>
    private sealed class ScriptedPlcClient : HardwareDeviceBase, IPlcClient
    {
        private readonly Queue<ushort> _collectFlags;

        public ScriptedPlcClient(params ushort[] collectFlags)
            : base("VpScanFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc)
            => _collectFlags = new Queue<ushort>(collectFlags);

        public List<(string Address, object? Value)> Writes { get; } = [];

        public bool IsConnected => true;

        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
        {
            ushort value = _collectFlags.Count > 1 ? _collectFlags.Dequeue() : _collectFlags.Peek();
            return Task.FromResult((T)(object)value);
        }

        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
        {
            Writes.Add((address, value));
            return Task.CompletedTask;
        }

        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        protected override void Dispose(bool disposing) { }
    }

    /// <summary>捕获状态类投递的转换事件。</summary>
    private sealed class RecordingStateMachine : IStateMachine
    {
        public List<string> Events { get; } = [];

        public string Name => "V1";

        public string CurrentState => string.Empty;

        public MachineStatus Status => MachineStatus.Stopped;

        public string? LastError => null;

        public IStateMachineContext Context => throw new NotSupportedException();

        public event EventHandler<string>? StateChanged { add { } remove { } }

        public event EventHandler<StateMachineFaultedEventArgs>? Faulted { add { } remove { } }

        public Task StartAsync(string initialState, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task TriggerEventAsync(string eventName, CancellationToken cancellationToken = default)
        {
            Events.Add(eventName);
            return Task.CompletedTask;
        }

        public IReadOnlyList<string> GetAvailableEvents() => [];

        public void Dispose() { }
    }

    /// <summary>引擎侧上下文占位：被测状态只经构造注入的工位上下文取数据。</summary>
    private sealed class NullStateContext : IStateMachineContext
    {
        public string StationName => "V1";

        public string CurrentState => VirtualPositionStates.SequenceCheck;

        public IDictionary<string, object> Parameters { get; } = new Dictionary<string, object>();

        public CancellationToken CancellationToken => CancellationToken.None;

        public T? GetParameter<T>(string key) => default;

        public void SetParameter(string key, object value) => Parameters[key] = value;
    }

    private static VirtualPositionContext NewContext(ScriptedPlcClient plc, RecordingStateMachine machine)
    {
        var context = new VirtualPositionContext(1, "V1", "P1", plc)
        {
            Addresses = VirtualPositionPlcAddresses.CreateForStation(1),
            PollIntervalMs = 1,
        };
        context.AttachMachine(machine);
        return context;
    }

    [Fact]
    public async Task Verified_WritesScanFlag1_WaitsCollectFlag11_AndAdvances()
    {
        var plc = new ScriptedPlcClient(11);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
        context.SetPendingBarcode("ABC123");
        var state = new SequenceCheckState(context);

        await state.OnEnterAsync(new NullStateContext());
        await state.ExecuteAsync(new NullStateContext());

        VirtualPositionPlcAddresses a = context.Addresses;
        Assert.Equal("ABC123", context.SerialNumber);
        Assert.Contains(plc.Writes, w => w.Address == a.ScanFlagAddr && (ushort)w.Value! == 1);
        Assert.Equal(VirtualPositionEvents.BarcodeVerified, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task ProfileRuleFailure_WritesScanFlag5_AndReturnsToWait()
    {
        var plc = new ScriptedPlcClient(11);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
        context.Profile = new TestProfile { ProfileName = "P1", CodeRule = "ABC", CodeRuleRegularExpressionEnable = false };
        context.SetPendingBarcode("XYZ");
        var state = new SequenceCheckState(context);

        await state.OnEnterAsync(new NullStateContext());
        await state.ExecuteAsync(new NullStateContext());

        VirtualPositionPlcAddresses a = context.Addresses;
        Assert.Null(context.SerialNumber);
        Assert.False(string.IsNullOrWhiteSpace(context.ErrorMessage));
        Assert.Contains(plc.Writes, w => w.Address == a.ScanFlagAddr && (ushort)w.Value! == 5);
        Assert.Equal(VirtualPositionEvents.BarcodeInvalid, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task Timeout_ReturnsToWait_WithoutPlcWrites()
    {
        var plc = new ScriptedPlcClient(11);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
        context.ScanTimeoutMs = 20;
        var state = new SequenceCheckState(context);

        await state.OnEnterAsync(new NullStateContext());
        await state.ExecuteAsync(new NullStateContext());

        Assert.Empty(plc.Writes);
        Assert.False(string.IsNullOrWhiteSpace(context.ErrorMessage));
        Assert.Equal(VirtualPositionEvents.BarcodeInvalid, Assert.Single(machine.Events));
    }
}
