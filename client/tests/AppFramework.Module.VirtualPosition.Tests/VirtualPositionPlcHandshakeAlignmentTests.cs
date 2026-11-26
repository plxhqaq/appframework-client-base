using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Registry;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Module.VirtualPosition.States;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 虚位与旧程序 PLC 握手的对齐回归（逐条对照旧虚位工程状态类）：
/// <list type="bullet">
/// <item>Completed：旧 StateCompleted 的 CollectFlag=6 写入被注释 → 本侧只发 Reset，不写任何寄存器；</item>
/// <item>RunNegative：旧 StateRunStateNegative.CheckTorque 回程低限 → TestRunNegFlag=1 且只写一次；</item>
/// <item>EmergencyStop：旧 StateEmergencyStop.Execute 轮询 CollectFlag 非 0 即转 Stop → StopRequested 回待机；</item>
/// <item>物料未取出无法复位报警位：与扭力模块同口径，必须在本模块的报警监视点中声明。</item>
/// </list>
/// 遵 R1：本工程自成假 PLC 与断言，不引用 TorqueTest 的用例或基类。
/// </summary>
public sealed class VirtualPositionPlcHandshakeAlignmentTests
{
    /// <summary>按脚本返回采集标志的假 PLC：脚本耗尽后重复最后一个值；记录所有写入与读取次数。</summary>
    private sealed class ScriptedPlcClient : HardwareDeviceBase, IPlcClient
    {
        private readonly Queue<ushort> _collectFlags;

        public ScriptedPlcClient(params ushort[] collectFlags)
            : base("VpHandshakeFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc)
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

        public string Name => "VP1";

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
        public string StationName => "VP1";

        public string CurrentState => string.Empty;

        public IDictionary<string, object> Parameters { get; } = new Dictionary<string, object>();

        public CancellationToken CancellationToken => CancellationToken.None;

        public T? GetParameter<T>(string key) => default;

        public void SetParameter(string key, object value) => Parameters[key] = value;
    }

    /// <summary>档案管理器占位：Completed 的 ExecuteAsync 不读档案（刷新档案在 OnEnterAsync 且 ProfileName 为空时跳过）。</summary>
    private sealed class StubProfileManager : IProfileManager
    {
        public event EventHandler? ProfilesChanged { add { } remove { } }

        public string ProfilesDirectory => string.Empty;

        public IReadOnlyList<string> GetAllProfileNames() => [];

        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) => [];

        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) => [];

        public TestProfile? GetProfile(string name) => null;

        public void SaveProfile(TestProfile profile) => throw new NotSupportedException();

        public TestProfile Create(string moduleId, string name) => throw new NotSupportedException();

        public bool DeleteProfile(string name) => throw new NotSupportedException();

        public bool Exists(string name) => false;

        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => throw new NotSupportedException();

        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) => throw new NotSupportedException();
    }

    private static VirtualPositionContext NewContext(
        ScriptedPlcClient plc,
        RecordingStateMachine machine,
        VirtualPositionProfileSection? runSettings = null)
    {
        var context = new VirtualPositionContext(1, "VP1", string.Empty, plc)
        {
            Addresses = VirtualPositionPlcAddresses.CreateForStation(1),
            PollIntervalMs = 1,
        };

        if (runSettings is not null)
        {
            context.Profile = new TestProfile { ModuleSection = runSettings };
        }

        context.AttachMachine(machine);
        return context;
    }

    private static ChannelFrame Frame(params double[][] samples)
        => new("VpHandshakeFakePlc", ["ChX", "ChY"], samples);

    [Fact]
    public async Task Completed_DoesNotWriteCollectFlag_OnlyFiresReset()
    {
        var plc = new ScriptedPlcClient(0);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
        var state = new CompletedState(context, new StubProfileManager(), new ProcessingGraphEngine(new DataProcessingToolRegistry()));

        await state.ExecuteAsync(new NullStateContext());

        // 旧虚位 StateCompleted 的 CollectFlag=6 写入被注释（仅扭力为有效写入），此处不得回写
        Assert.Empty(plc.Writes);
        Assert.Equal(VirtualPositionEvents.Reset, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task RunNegative_LowLimit_WritesTestRunNegFlagOnce_ThenStopOnCollectFlagZero()
    {
        var run = new VirtualPositionProfileSection
        {
            TorqueChecked = true,
            TorqueLimitLow = -5,
            TorqueLimitPercentLow = 0.8,
            DegInterval = 0,
        };
        var plc = new ScriptedPlcClient(0);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine, run);
        var state = new RunNegativeState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);

        // 回程低限阈值 = -5 × 0.8 = -4；Y=-10 越阈 → 置回程低限请求
        context.OnChannelFrame(Frame([12, -10]));

        await state.ExecuteAsync(engineContext);
        // 第二轮验证“只写一次”：标志已标记，不得重复写 TestRunNegFlag
        await state.ExecuteAsync(engineContext);

        VirtualPositionPlcAddresses a = context.Addresses;
        Assert.Single(plc.Writes, w => w.Address == a.TestRunNegFlagAddr && Equals(w.Value, (ushort)1));
        Assert.Contains(plc.Writes, w => w.Address == a.TestEndFlagAddr && Equals(w.Value, (ushort)1));
        Assert.All(machine.Events, evt => Assert.Equal(VirtualPositionEvents.StopRequested, evt));
        Assert.NotEmpty(machine.Events);
    }

    [Fact]
    public async Task EmergencyStop_WritesCollectFlag5_AndReturnsToWaitWhenPlcFlagBecomesNonZero()
    {
        var plc = new ScriptedPlcClient(0, 0, 1);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
        var state = new EmergencyStopState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);
        await state.ExecuteAsync(engineContext);

        VirtualPositionPlcAddresses a = context.Addresses;
        Assert.Single(plc.Writes);
        Assert.Equal(a.CollectFlagAddr, plc.Writes[0].Address);
        Assert.Equal((ushort)5, Assert.IsType<ushort>(plc.Writes[0].Value));

        // 对齐旧 StateEmergencyStop.Execute：CollectFlag 非 0 → 转 Stop（新架构为 StopRequested → Wait）
        Assert.Equal(VirtualPositionEvents.StopRequested, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task EmergencyStop_KeepsPollingWhilePlcFlagStaysZero()
    {
        var plc = new ScriptedPlcClient(0);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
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

    [Fact]
    public void HardwareAlarmPoints_DeclareMaterialNotRemovedAlarm_SameShapeAsTorqueTest()
    {
        var plc = new ScriptedPlcClient(0);
        VirtualPositionContext context = NewContext(plc, new RecordingStateMachine());

        HardwareAlarmPoint point = Assert.Single(
            context.GetHardwareAlarmPoints(),
            p => p.Key == nameof(VirtualPositionPlcAddresses.MaterialNotRemovedAlarmAddr));

        Assert.Equal(context.Addresses.MaterialNotRemovedAlarmAddr, point.Address);
        Assert.Equal(HwAlarmLevel.Warning, point.Level);
        Assert.Equal(HwAlarmTrigger.HighLevel, point.Trigger);
        Assert.False(string.IsNullOrWhiteSpace(point.Message));
    }
}
