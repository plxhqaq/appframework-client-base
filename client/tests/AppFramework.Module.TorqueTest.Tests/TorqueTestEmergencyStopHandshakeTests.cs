using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.TorqueTest.Models;
using AppFramework.Module.TorqueTest.States;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 扭力与旧程序 PLC 握手的对齐回归（依 R1 自成假 PLC 与断言，不引用 VirtualPosition 的任何类型或用例）：
/// <list type="bullet">
/// <item>EmergencyStop：对齐旧 StateEmergencyStop.Execute（<c>CollectFlagValue != 0 → Stop</c>），
///   新架构为 StopRequested → Wait，急停不再永久卡死；全 0 时驻留轮询不退出；</item>
/// <item>物料未取出无法复位报警位：L128 + (工位号-1)，工位 1/2/3 = 22656/22657/22658，
///   必须以 Warning / HighLevel 监视点声明（与虚位模块同口径，防后续维护只改一个模块）。</item>
/// </list>
/// </summary>
public sealed class TorqueTestEmergencyStopHandshakeTests
{
    /// <summary>按脚本返回采集标志的假 PLC：脚本耗尽后重复最后一个值；记录所有写入与读取次数。</summary>
    private sealed class ScriptedPlcClient : HardwareDeviceBase, IPlcClient
    {
        private readonly Queue<ushort> _collectFlags;

        public ScriptedPlcClient(params ushort[] collectFlags)
            : base("TtEmergencyFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc)
            => _collectFlags = new Queue<ushort>(collectFlags);

        public List<(string Address, object? Value)> Writes { get; } = [];

        public int ReadCount { get; private set; }

        public bool IsConnected => true;

        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
        {
            ReadCount++;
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

        public string CurrentState => string.Empty;

        public IDictionary<string, object> Parameters { get; } = new Dictionary<string, object>();

        public CancellationToken CancellationToken => CancellationToken.None;

        public T? GetParameter<T>(string key) => default;

        public void SetParameter(string key, object value) => Parameters[key] = value;
    }

    private static TorqueTestContext NewContext(ScriptedPlcClient plc, RecordingStateMachine machine)
    {
        // ProfileName 留空：急停路径不读档案（刷新档案在状态机启动握手侧）
        var context = new TorqueTestContext(1, "T1", string.Empty, plc)
        {
            Addresses = TorqueTestPlcAddresses.CreateForStation(1),
            PollIntervalMs = 1,
        };
        context.AttachMachine(machine);
        return context;
    }

    [Fact]
    public async Task EmergencyStop_WritesCollectFlag5_AndReturnsToWaitWhenPlcFlagBecomesNonZero()
    {
        var plc = new ScriptedPlcClient(0, 0, 1);
        var machine = new RecordingStateMachine();
        TorqueTestContext context = NewContext(plc, machine);
        var state = new EmergencyStopState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);
        await state.ExecuteAsync(engineContext);

        TorqueTestPlcAddresses a = context.Addresses;
        // Enter 通知 PLC 异常状态：CollectFlag=5（旧 StateEmergencyStop.Enter）
        Assert.Single(plc.Writes);
        Assert.Equal(a.CollectFlagAddr, plc.Writes[0].Address);
        Assert.Equal((ushort)5, Assert.IsType<ushort>(plc.Writes[0].Value));

        // 对齐旧 StateEmergencyStop.Execute：CollectFlag 非 0 → 转 Stop（新架构为 StopRequested → Wait）
        Assert.Equal(TorqueTestEvents.StopRequested, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task EmergencyStop_KeepsPollingWhilePlcFlagStaysZero()
    {
        var plc = new ScriptedPlcClient(0);
        var machine = new RecordingStateMachine();
        TorqueTestContext context = NewContext(plc, machine);
        var state = new EmergencyStopState(context);
        var engineContext = new NullStateContext();

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(50);

        // 采集标志恒 0：驻留轮询直到外部取消（取消由状态机框架统一处理）。
        // 取消可能落在 Task.Delay 上抛出、也可能正好落在轮询边界让循环正常退出，两者同属“驻留后被取消”
        try
        {
            await state.ExecuteAsync(engineContext, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // 预期路径：取消经取消令牌传出，不投递任何转换事件
        }

        Assert.True(plc.ReadCount >= 2, $"应持续轮询，实际读取 {plc.ReadCount} 次");
        Assert.Empty(machine.Events);
    }

    [Theory]
    [InlineData(1, "22656")]
    [InlineData(2, "22657")]
    [InlineData(3, "22658")]
    public void MaterialNotRemovedAlarm_DefaultsToL128PlusStationOffset(int station, string expectedAddress)
    {
        // L 区报警位 = 128 + 22528 + (工位号-1)：工位 1/2/3 = L128/L129/L130
        Assert.Equal(expectedAddress, TorqueTestPlcAddresses.CreateForStation(station).MaterialNotRemovedAlarmAddr);
    }

    [Fact]
    public void HardwareAlarmPoints_DeclareMaterialNotRemovedAlarm_SameShapeAsVirtualPosition()
    {
        var plc = new ScriptedPlcClient(0);
        TorqueTestContext context = NewContext(plc, new RecordingStateMachine());

        HardwareAlarmPoint point = Assert.Single(
            context.GetHardwareAlarmPoints(),
            p => p.Key == nameof(TorqueTestPlcAddresses.MaterialNotRemovedAlarmAddr));

        Assert.Equal(context.Addresses.MaterialNotRemovedAlarmAddr, point.Address);
        Assert.Equal(HwAlarmLevel.Warning, point.Level);
        Assert.Equal(HwAlarmTrigger.HighLevel, point.Trigger);
        Assert.False(string.IsNullOrWhiteSpace(point.Message));
    }
}
