using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Module.VirtualPosition.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 清零检查写入集合回归：对齐旧虚位程序 StateStartZeroCheck——该段对 PLC 只有一条写入链路
/// （预载变位 PositionChange_SetPosition float + PositionChange_Flag=1），
/// CollectFlag/ScanFlag/TestEndFlag/TestRunNegFlag 一律不写。
/// 现场故障：该状态原本照抄扭力模块，读到 11 时回写 CollectFlag=0 + ScanFlag=1，
/// 回写 0 会覆盖 PLC 的请求寄存器被当作停止请求，机构刚进清零检查即被中止；
/// 同时克隆带入的 TestEndFlag/TestRunNegFlag 写入也是旧虚位程序清零段没有的行为。
/// 另锁定 0 的旧语义：读到 0 即 PLC 停止请求（不再屏蔽所谓“自身受理回写的 0”）。
/// </summary>
public sealed class VirtualPositionStartZeroCheckHandshakeTests
{
    /// <summary>按脚本返回采集标志的假 PLC：脚本耗尽后重复最后一个值；记录所有写入。</summary>
    private sealed class ScriptedPlcClient : HardwareDeviceBase, IPlcClient
    {
        private readonly Queue<ushort> _collectFlags;

        public ScriptedPlcClient(params ushort[] collectFlags)
            : base("VpZeroCheckFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc)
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

        public string CurrentState => VirtualPositionStates.StartZeroCheck;

        public IDictionary<string, object> Parameters { get; } = new Dictionary<string, object>();

        public CancellationToken CancellationToken => CancellationToken.None;

        public T? GetParameter<T>(string key) => default;

        public void SetParameter(string key, object value) => Parameters[key] = value;
    }

    private static VirtualPositionContext NewContext(
        ScriptedPlcClient plc,
        RecordingStateMachine machine,
        VirtualPositionProfileSection? runSettings = null)
    {
        var context = new VirtualPositionContext(1, "VP1", "PV1", plc)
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
        => new("VpZeroCheckFakePlc", ["ChX", "ChY"], samples);

    [Fact]
    public async Task ZeroCheck_DoesNotWriteAnyPlcFlag_AndAdvancesOnCollectFlag1()
    {
        var plc = new ScriptedPlcClient(11, 11, 1);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
        var state = new StartZeroCheckState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);
        await state.ExecuteAsync(engineContext);

        // 关键回归：清零段不写任何握手标志（旧虚位程序 StateStartZeroCheck 只写预载变位）
        Assert.Empty(plc.Writes);
        Assert.Equal(VirtualPositionEvents.ZeroCheckCompleted, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task ZeroCheck_CollectFlagZero_RequestsStopWithoutWritingAnyPlcFlag()
    {
        var plc = new ScriptedPlcClient(11, 0);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine);
        var state = new StartZeroCheckState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);
        await state.ExecuteAsync(engineContext);

        Assert.Empty(plc.Writes);
        Assert.Equal(VirtualPositionEvents.StopRequested, Assert.Single(machine.Events));
    }

    [Fact]
    public async Task ZeroCheck_PreloadDisplacement_WritesOnlyPositionChangeFlags()
    {
        var run = new VirtualPositionProfileSection
        {
            StartCheckEnableZero = true,
            StartCheckTorqueZero = 1.0,
            AngleLow = -10.0,
            StartCheckAngleZero = 2.0,
            DegInterval = 0.1,
        };
        var plc = new ScriptedPlcClient(11, 0);
        var machine = new RecordingStateMachine();
        VirtualPositionContext context = NewContext(plc, machine, run);
        var state = new StartZeroCheckState(context);
        var engineContext = new NullStateContext();

        await state.OnEnterAsync(engineContext);

        // 清零监视样本：|Y|=3 > 阈值 1，触发预载变位；角度 5.04 按 DegInterval 小数位取整为 5.0，
        // AngleLow ≤ 0 → 目标角度 = 5.0 - 2.0 = 3.0
        context.OnChannelFrame(Frame([5.04, 3.0]));

        await state.ExecuteAsync(engineContext);

        VirtualPositionPlcAddresses a = context.Addresses;

        // 清零段唯一的写入链路：变位目标（float）+ 变位标志（ushort 1）
        Assert.Equal(2, plc.Writes.Count);
        Assert.Equal(a.PositionChangeSetPositionAddr, plc.Writes[0].Address);
        Assert.Equal(3.0f, Assert.IsType<float>(plc.Writes[0].Value));
        Assert.Equal(a.PositionChangeFlagAddr, plc.Writes[1].Address);
        Assert.Equal((ushort)1, Assert.IsType<ushort>(plc.Writes[1].Value));

        Assert.Equal(VirtualPositionEvents.StopRequested, Assert.Single(machine.Events));
    }
}
