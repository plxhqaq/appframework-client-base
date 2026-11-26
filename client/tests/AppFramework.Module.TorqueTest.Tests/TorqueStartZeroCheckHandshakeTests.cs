using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.TorqueTest.Models;
using AppFramework.Module.TorqueTest.States;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 清零检查握手回归：PLC 启动请求(11) 的唯一应答是 TestEndFlag=1，本状态不得回写 CollectFlag。
/// 现场故障：清零检查读到 11 时回写 CollectFlag=0，PLC 按停止处理，机构刚起步就被中止；
/// 旧程序 StateStartZeroCheck 只在 Enter 写 TestEndFlag=1，CollectFlag 全程由 PLC 驱动。
/// 同时锁定 0 的旧语义：进入本状态后读到 0 即 PLC 停止请求（不再屏蔽所谓“自身受理回写的 0”）。
/// </summary>
public sealed class TorqueStartZeroCheckHandshakeTests
{
    /// <summary>按脚本返回采集标志的假 PLC：脚本耗尽后重复最后一个值；记录所有写入。</summary>
    private sealed class ScriptedPlcClient : HardwareDeviceBase, IPlcClient
    {
        private readonly Queue<ushort> _collectFlags;

        public ScriptedPlcClient(params ushort[] collectFlags)
            : base("TtZeroCheckFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc)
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

    /// <summary>捕获状态类投递的转换事件（不驱动真实线程机，避免计时敏感）。</summary>
    private sealed class RecordingStateMachine : IStateMachine
    {
        public List<string> Events { get; } = [];

        public string Name => "T1";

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

    /// <summary>引擎侧上下文占位：被测状态只经构造注入的工位上下文取数据，入口参数不参与。</summary>
    private sealed class NullStateContext : IStateMachineContext
    {
        public string StationName => "T1";

        public string CurrentState => TorqueTestStates.StartZeroCheck;

        public IDictionary<string, object> Parameters { get; } = new Dictionary<string, object>();

        public CancellationToken CancellationToken => CancellationToken.None;

        public T? GetParameter<T>(string key) => default;

        public void SetParameter(string key, object value) => Parameters[key] = value;
    }

    private static TorqueTestContext NewContext(ScriptedPlcClient plc, RecordingStateMachine machine)
    {
        var context = new TorqueTestContext(1, "T1", "P1", plc)
        {
            Addresses = TorqueTestPlcAddresses.CreateForStation(1),
            PollIntervalMs = 1,
        };
        context.AttachMachine(machine);
        return context;
    }

    [Fact]
    public async Task ZeroCheck_AcksStartRequestWithTestEndFlagOnly_AndAdvancesOnCollectFlag1()
    {
        var plc = new ScriptedPlcClient(11, 11, 1);
        var machine = new RecordingStateMachine();
        TorqueTestContext context = NewContext(plc, machine);
        var state = new StartZeroCheckState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);
        await state.ExecuteAsync(engineContext);

        TorqueTestPlcAddresses a = context.Addresses;

        // 关键回归：清零检查绝不回写 PLC 的请求寄存器——写 0 会被 PLC 当作停止请求
        Assert.DoesNotContain(plc.Writes, w => w.Address == a.CollectFlagAddr);

        // 应答只走 TestEndFlag=1：Enter 一次 + 读到 11 重发一次，且均以 ushort 写出
        List<(string Address, object? Value)> acks = plc.Writes.Where(w => w.Address == a.TestEndFlagAddr).ToList();
        Assert.Equal(2, acks.Count);
        Assert.All(acks, w => Assert.Equal((ushort)1, Assert.IsType<ushort>(w.Value)));

        Assert.Equal(TorqueTestEvents.ZeroCheckCompleted, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task ZeroCheck_CollectFlagZero_RequestsStopWithoutWritingCollectFlag()
    {
        var plc = new ScriptedPlcClient(11, 0);
        var machine = new RecordingStateMachine();
        TorqueTestContext context = NewContext(plc, machine);
        var state = new StartZeroCheckState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);
        await state.ExecuteAsync(engineContext);

        TorqueTestPlcAddresses a = context.Addresses;

        Assert.DoesNotContain(plc.Writes, w => w.Address == a.CollectFlagAddr);
        Assert.Equal(TorqueTestEvents.StopRequested, Assert.Single(machine.Events));
    }
}
