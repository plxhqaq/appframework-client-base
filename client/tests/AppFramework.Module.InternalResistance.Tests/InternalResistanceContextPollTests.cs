using AppFramework.Core.Config.Model.Configuration;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.InternalResistance;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceContextPollTests
{
    private static InternalResistanceContext Create(FakeWordAccess plc, InternalResistanceStationSection? station = null,
        Func<DateTimeOffset>? clock = null, int stationNumber = 1)
        => new(
            stationNumber: stationNumber,
            stationName: "电阻工位",
            profileName: "P1",
            instrumentName: string.Empty,
            plcName: "PLC1",
            stationSection: station ?? new InternalResistanceStationSection(),
            testWordAccess: plc,
            clock: clock);

    [Fact]
    public async Task PollIdle_StartRequest_AcksTesting_ReadsBarcode_AndQueuesSide()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-LEFT";
        InternalResistanceContext context = Create(plc);

        await context.PollIdleAsync(CancellationToken.None);

        Assert.Equal((ushort)2, plc.Words["DM310"]);
        Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());
        Assert.Equal("SN-LEFT", context.GetBarcode("工位1"));
    }

    [Fact]
    public async Task PollIdle_Station2_UsesPointTableAddresses()
    {
        FakeWordAccess plc = new();
        plc.Words["DM302"] = 1;
        plc.Strings["DM340"] = "R";
        InternalResistanceContext context = Create(plc, stationNumber: 2);

        await context.PollIdleAsync(CancellationToken.None);

        Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());
        Assert.Equal("R", context.GetBarcode("工位1"));
        Assert.Equal((ushort)2, plc.Words["DM311"]);
        Assert.False(plc.Words.ContainsKey("DM310"));
    }

    [Fact]
    public async Task PollIdle_ResetRequest_WritesZeros_AndClearsAwaitingState()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 0b10;
        plc.Words["DM310"] = 1;
        InternalResistanceContext context = Create(plc);

        await context.PollIdleAsync(CancellationToken.None);

        Assert.Equal((ushort)0, plc.Words["DM310"]);
        Assert.Equal((ushort)0, plc.Words["DM313"]);
    }

    [Fact]
    public async Task PollIdle_AwaitingReset_IgnoresStart_UntilResetArrives()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN";
        InternalResistanceContext context = Create(plc);

        await context.PollIdleAsync(CancellationToken.None);
        context.TakePendingRuns();
        context.MarkResultWritten("工位1");

        await context.PollIdleAsync(CancellationToken.None);
        Assert.Empty(context.TakePendingRuns());

        // 触发握手仍应完成，但上轮结果取走前不得开新测试
        plc.Words["DM301"] = 0;
        await context.PollIdleAsync(CancellationToken.None);
        plc.Words["DM301"] = 1;
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Equal((ushort)2, plc.Words["DM310"]);
        Assert.Empty(context.TakePendingRuns());

        // ResultReceived 复位请求清掉上轮应答后，下一轮触发才能入队
        plc.Words["DM301"] = 2;
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Equal((ushort)0, plc.Words["DM310"]);
        plc.Words["DM301"] = 1;
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());
    }

    [Fact]
    public async Task PollIdle_AwaitingReset_ReleasesAfterTimeout_AndClearsAcknowledgement()
    {
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN";
        InternalResistanceContext context = Create(plc,
            new InternalResistanceStationSection { ResultReceivedTimeoutMs = 1000 }, () => now);
        await context.PollIdleAsync(CancellationToken.None);
        context.TakePendingRuns();
        context.MarkResultWritten("工位1");
        plc.Words["DM301"] = 0;

        now += TimeSpan.FromMilliseconds(500);
        await context.PollIdleAsync(CancellationToken.None);
        Assert.True(context.HasPlcAcknowledgement("工位1"));

        now += TimeSpan.FromMilliseconds(600);
        await context.PollIdleAsync(CancellationToken.None);
        Assert.False(context.HasPlcAcknowledgement("工位1"));
        Assert.Equal((ushort)0, plc.Words["DM310"]);
        Assert.Equal((ushort)0, plc.Words["DM313"]);
    }

    [Fact]
    public async Task PollIdle_CustomSerialNumberStartAddress_ReadsBarcodeFromConfiguredWord()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM500"] = "SN-CUSTOM";
        InternalResistanceContext context = Create(plc,
            new InternalResistanceStationSection { SerialNumberStartAddress = "DM500" });

        await context.PollIdleAsync(CancellationToken.None);

        Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());
        Assert.Equal("SN-CUSTOM", context.GetBarcode("工位1"));
    }

    [Fact]
    public async Task PollIdle_EmptyBarcode_WritesNgResult_AndDoesNotQueue()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        InternalResistanceContext context = Create(plc,
            new InternalResistanceStationSection { TimestampFallbackWhenBarcodeEmpty = false });

        await context.PollIdleAsync(CancellationToken.None);

        Assert.Empty(context.TakePendingRuns());
        Assert.Equal((ushort)2, plc.Words["DM313"]);
        Assert.Equal((ushort)3, plc.Words["DM310"]);

        // PLC 看到收触发完成写 1 后复位触发，下一轮收触发完成位随触发归零
        plc.Words["DM301"] = 0;
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Equal((ushort)1, plc.Words["DM310"]);
    }

    [Fact]
    public async Task PollIdle_WriteFailure_IsContained_AndDoesNotQueue()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "L";
        plc.ThrowOnWrite.Add("DM310");
        InternalResistanceContext context = Create(plc);

        await context.PollIdleAsync(CancellationToken.None);

        Assert.Empty(context.TakePendingRuns());
        Assert.False(plc.Words.ContainsKey("DM310")); // 应答没写出去不得入队
        Assert.Equal(string.Empty, context.GetBarcode("工位1"));
    }

    [Fact]
    public async Task PollIdle_StateLeavesWaitDuringBarcodeRead_DoesNotQueueOrStart()
    {
        // 条码读完后才发现状态机已被其他启动源推出 Wait：触发握手已完成，但不再入队/触发 Start
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-LEFT";
        ScriptedStateMachine machine = new();
        InternalResistanceContext context = Create(plc);
        context.AttachMachine(machine);
        plc.BeforeBarcodeRead = () => machine.CurrentState = InternalResistanceStates.Testing;

        await context.PollIdleAsync(CancellationToken.None);

        Assert.Empty(context.TakePendingRuns());
        Assert.Equal((ushort)2, plc.Words["DM310"]);
        Assert.Empty(machine.Events);
    }

    [Fact]
    public async Task EnsureDevices_RetriesInstrument_AfterPlcAlreadyResolved()
    {
        // PLC 先解析成功后，仪器仍须按 1s 节流继续重试（不得被 PLC 的早退永久堵死）
        FakeRegistry registry = new(new FakePlcClient());
        InternalResistanceContext context = new(
            stationNumber: 1,
            stationName: "电阻工位",
            profileName: "P1",
            instrumentName: string.Empty,
            plcName: "PLC1",
            moduleSectionJson: null,
            hardwareRegistry: registry);

        Assert.Null(context.ResolveInstrument());
        Assert.NotNull(context.ResolvePlc());

        FakeInstrument instrument = new("TH2518A30-1", "TH2518A30");
        registry.Register(instrument);
        await Task.Delay(1100); // 越过 1s 解析节流

        Assert.Same(instrument, context.ResolveInstrument());
    }

    [Fact]
    public void ResolveInstrument_ReplacedSameNameBinding_IsPickedUpImmediately()
    {
        FakeRegistry registry = new(new FakePlcClient());
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        InternalResistanceContext context = new(
            stationNumber: 1,
            stationName: "电阻工位",
            profileName: "P1",
            instrumentName: "TH-1",
            plcName: "PLC1",
            moduleSectionJson: null,
            hardwareRegistry: registry,
            clock: () => now);
        FakeInstrument original = new("TH-1", HardwareDeviceTypes.TH2518A30);
        registry.Register(original);

        Assert.Same(original, context.ResolveInstrument());
        Assert.True(registry.Unregister(HardwareCategory.Instrument, original.Name));
        FakeInstrument replacement = new(original.Name, HardwareDeviceTypes.TH2518A30);
        registry.Register(replacement);

        Assert.Same(replacement, context.ResolveInstrument());
    }

    [Fact]
    public void ResolveInstrument_BoundNameWithWrongType_FallsBackOnlyToTh2518A30()
    {
        FakeInstrument wrong = new("Shared", "UC2836B");
        FakeInstrument expected = new("TH2518A30-1", "TH2518A30");
        FakeRegistry registry = new(wrong, expected);
        InternalResistanceContext context = new(
            stationNumber: 1,
            stationName: "电阻工位",
            profileName: "P1",
            instrumentName: "Shared",
            plcName: string.Empty,
            moduleSectionJson: null,
            hardwareRegistry: registry);

        Assert.Same(expected, context.ResolveInstrument());
    }

    [Theory]
    [InlineData(true, "MANUAL")]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public async Task Poll_EmptyPlcBarcode_UsesOneTimeManualThenTimestampFallback(bool fallback, string? manual)
    {
        FakeWordAccess plc = new();
        InternalResistanceStationSection station = new() { TimestampFallbackWhenBarcodeEmpty = fallback };
        InternalResistanceContext context = Create(plc, station);
        if (manual is not null) context.SetPendingBarcode(manual);
        plc.Words["DM301"] = 1;

        await context.PollIdleAsync();

        string barcode = context.GetBarcode("工位1");
        if (manual is not null) Assert.Equal(manual, barcode);
        else if (fallback) Assert.Matches(@"^\d{17}$", barcode);
        else Assert.Empty(barcode);
        if (!fallback && manual is null)
        {
            Assert.Empty(context.TakePendingRuns());
            Assert.Equal((ushort)2, plc.Words["DM313"]);
            Assert.Equal((ushort)3, plc.Words["DM310"]);
        }
        else
        {
            Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());
        }
        Assert.Null(context.PendingBarcode);
    }

    [Fact]
    public async Task Poll_IoFailure_BackOffAndSuccessClearsError()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "L";
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        InternalResistanceContext context = Create(plc, clock: () => now);
        int reads = 0;
        plc.BeforeReadWord = address => { if (address == "DM310") reads++; };
        plc.ThrowOnRead.Add("DM310");

        await context.PollIdleAsync();
        Assert.Empty(context.TakePendingRuns());
        Assert.Equal(1, reads);
        now = now.AddMilliseconds(999);
        await context.PollIdleAsync();
        Assert.Equal(1, reads);
        now = now.AddMilliseconds(1);
        plc.ThrowOnRead.Clear();
        await context.PollIdleAsync();
        Assert.Equal(2, reads);
        Assert.Equal((ushort)2, plc.Words["DM310"]);
        Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());
    }

    [Fact]
    public async Task Poll_AcknowledgedSideIoFailure_BacksOffReconciliationAndNormalPollTogether()
    {
        FakeWordAccess plc = new();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "L";
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        InternalResistanceContext context = Create(plc, clock: () => now);
        await context.PollIdleAsync();
        Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());

        int reads = 0;
        plc.BeforeReadWord = address => { if (address == "DM310") reads++; };
        plc.ThrowOnRead.Add("DM310");

        await context.PollIdleAsync();
        Assert.Equal(1, reads);
        now = now.AddMilliseconds(999);
        await context.PollIdleAsync();
        Assert.Equal(1, reads);
        now = now.AddMilliseconds(1);
        plc.ThrowOnRead.Clear();
        await context.PollIdleAsync();
        Assert.Equal(2, reads);
    }

    internal sealed class FakeWordAccess : IPlcWordAccess
    {
        public Dictionary<string, ushort> Words { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);

        /// <summary>写这些地址时抛异常（模拟单块握手失败）。</summary>
        public HashSet<string> ThrowOnWrite { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ThrowOnRead { get; } = new(StringComparer.Ordinal);
        public Action<string>? BeforeReadWord { get; set; }

        /// <summary>读条码前的回调（模拟读条码期间并发启动源改变状态机状态）。</summary>
        public Action? BeforeBarcodeRead { get; set; }

        public Task<ushort> ReadWordAsync(string address, CancellationToken ct)
        {
            BeforeReadWord?.Invoke(address);
            if (ThrowOnRead.Contains(address)) throw new InvalidOperationException($"读 {address} 失败（模拟）");
            return Task.FromResult(Words.GetValueOrDefault(address));
        }

        public Task WriteWordAsync(string address, ushort value, CancellationToken ct)
        {
            if (ThrowOnWrite.Contains(address))
            {
                throw new InvalidOperationException($"写 {address} 失败（模拟）");
            }

            Words[address] = value;
            return Task.CompletedTask;
        }

        public Task WriteBitsAsync(string address, IReadOnlyList<(int BitIndex, bool Value)> bits, CancellationToken ct)
        {
            if (ThrowOnWrite.Contains(address))
            {
                throw new InvalidOperationException($"写 {address} 失败（模拟）");
            }

            ushort word = Words.GetValueOrDefault(address);
            foreach ((int bitIndex, bool value) in bits)
            {
                word = value ? PlcBitOperations.SetBit(word, bitIndex) : PlcBitOperations.ClearBit(word, bitIndex);
            }
            Words[address] = word;
            return Task.CompletedTask;
        }

        public Task<string> ReadStringAsync(string address, int length, CancellationToken ct)
        {
            BeforeBarcodeRead?.Invoke();
            return Task.FromResult(Strings.GetValueOrDefault(address, string.Empty));
        }
    }

    /// <summary>可改状态的假状态机：只记录投递的事件，不跑线程（避免计时敏感）。</summary>
    private sealed class ScriptedStateMachine : IStateMachine
    {
        public string CurrentState { get; set; } = InternalResistanceStates.Wait;

        public List<string> Events { get; } = [];

        public string Name => "IR1";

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

        public void Dispose()
        {
        }
    }

    /// <summary>极简注册表：设备清单可追加（模拟仪器后补注册）。</summary>
    private sealed class FakeRegistry : IHardwareRegistry
    {
        private readonly List<IHardwareDevice> _devices;

        public FakeRegistry(params IHardwareDevice[] devices) => _devices = [.. devices];

        public IReadOnlyList<IHardwareDevice> Devices => _devices.AsReadOnly();

        public event EventHandler<IHardwareDevice>? DeviceAdded { add { } remove { } }

        public event EventHandler<IHardwareDevice>? DeviceRemoved { add { } remove { } }

        public void Register(IHardwareDevice device) => _devices.Add(device);

        public bool Unregister(HardwareCategory category, string name)
            => _devices.RemoveAll(d => d.Category == category && d.Name == name) > 0;

        public IHardwareDevice? Get(HardwareCategory category, string name)
            => _devices.FirstOrDefault(d => d.Category == category && d.Name == name);
    }

    /// <summary>假仪器：只承载名称/类型，命令面不被解析逻辑触碰。</summary>
    private sealed class FakeInstrument : HardwareDeviceBase, IInstrumentDevice
    {
        public FakeInstrument(string name, string typeId)
            : base(name, typeId, "TEST_Display", HardwareCategory.Instrument)
        {
        }

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("解析逻辑不应发送命令");

        public Task SendAsync(string command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("解析逻辑不应发送命令");

        public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived
        {
            add { }
            remove { }
        }
    }

    /// <summary>最小假 PLC：只满足上下文构造与解析需要，业务方法一律占位。</summary>
    private sealed class FakePlcClient : HardwareDeviceBase, IPlcClient
    {
        public FakePlcClient() : base("PLC1", HardwareDeviceTypes.KeyenceMc, "TestPlc", HardwareCategory.Plc)
        {
        }

        public bool IsConnected => false;

        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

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

        protected override void Dispose(bool disposing)
        {
        }
    }
}
