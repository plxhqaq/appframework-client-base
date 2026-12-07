using AppFramework.Core.Config.Model.Configuration;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.Testing;

namespace AppFramework.Module.ResistanceTest.Tests;

/// <summary>共享测试夹具：PLC 整字读写和仪表命令均留在内存，不接触现场设备。</summary>
internal static class ResistanceTestFakes
{
    public static FakePlcClient CreatePlc() => new();
    public static FakeInstrument CreateInstrument(string payload, string typeId = "LcrSerial", string? name = null) =>
        new(payload, typeId, name);
    public static FakeRegistry CreateRegistry(params IHardwareDevice[] devices) => new(devices);

    public static ResistanceTestContext CreateContext(
        ResistanceTestDefinition definition,
        FakePlcClient plc,
        FakeRegistry registry,
        FakeInstrument? instrument = null,
        PreTestValidationPipeline? validation = null,
        IInsulationSafetyFixture? fixture = null,
        Func<DateTimeOffset>? clock = null)
    {
        FakeInstrument? resolvedInstrument = instrument;
        IResistanceTestEngine engine = definition.EngineKind == ResistanceTestEngineKind.Keithley2602
            ? new InsulationResistanceEngineDispatcher(new Keithley2602InsulationEngine(fixture), new Th2690InsulationEngine())
            : CreateEngine(definition, fixture);
        return new ResistanceTestContext(
            definition, 1, "电阻工位", "P1", resolvedInstrument?.Name ?? string.Empty,
            plc.Name, string.Empty, registry, clock)
        {
            Profile = new AppFramework.Service.Profile.Models.TestProfile
            {
                ProfileName = "P1",
                ModuleId = definition.ModuleId,
                ModuleSection = definition.CreateProfile()
            },
            Runner = new ResistanceTestSubStationRunner(definition, engine),
            Engine = engine,
            PreTestValidation = validation
        };
    }

    private static IResistanceTestEngine CreateEngine(
        ResistanceTestDefinition definition, IInsulationSafetyFixture? fixture) =>
        definition.EngineKind switch
        {
            ResistanceTestEngineKind.Keithley2602 => new Keithley2602InsulationEngine(fixture),
            ResistanceTestEngineKind.LcrSerial => new LcrSerialEngine(),
            ResistanceTestEngineKind.Th2518A30 => new EcgResistanceEngine(),
            _ => throw new NotSupportedException()
        };
}

/// <summary>记录命令并按脚本返回响应的假仪表。</summary>
internal sealed class FakeInstrument(string payload, string typeId, string? name = null)
    : HardwareDeviceBase(name ?? $"仪表-{Guid.NewGuid():N}", typeId, "FakeInstrument", HardwareCategory.Instrument), IInstrumentDevice
{
    public List<string> SentCommands { get; } = [];
    public List<string> QueriedCommands { get; } = [];
    public int QueryCount { get; private set; }
    public int? FailCommandNumber { get; set; }
    public string Payload { get; set; } = payload;

    protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
    {
        QueriedCommands.Add(command);
        QueryCount++;
        return Task.FromResult(Payload);
    }

    public Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        SentCommands.Add(command);
        if (FailCommandNumber == SentCommands.Count) throw new InvalidOperationException($"模拟第 {SentCommands.Count} 条命令失败");
        return Task.CompletedTask;
    }

    public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived { add { } remove { } }
}

/// <summary>最小 PLC 假客户端：仅实现共享协议使用的整字读写。</summary>
internal sealed class FakePlcClient()
    : HardwareDeviceBase("PLC1", HardwareDeviceTypes.KeyenceMc, "TestPlc", HardwareCategory.Plc), IPlcClient
{
    public Dictionary<string, ushort> Words { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);
    public bool IsConnected => true;

    public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
    {
        if (typeof(T) == typeof(ushort)) return Task.FromResult((T)(object)Words.GetValueOrDefault(address));
        if (typeof(T) == typeof(string)) return Task.FromResult((T)(object)Strings.GetValueOrDefault(address, string.Empty));
        throw new NotSupportedException();
    }

    public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
    {
        if (value is not ushort word) throw new NotSupportedException();
        Words[address] = word;
        return Task.CompletedTask;
    }

    public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ushort> ToggleShieldingAsync(string shieldAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    protected override void Dispose(bool disposing) { }
}

/// <summary>按类别和名称查找设备的假注册表。</summary>
internal sealed class FakeRegistry(params IHardwareDevice[] devices) : IHardwareRegistry
{
    private readonly List<IHardwareDevice> _devices = [.. devices];
    public IReadOnlyList<IHardwareDevice> Devices => _devices.AsReadOnly();
    public event EventHandler<IHardwareDevice>? DeviceAdded { add { } remove { } }
    public event EventHandler<IHardwareDevice>? DeviceRemoved { add { } remove { } }
    public void Register(IHardwareDevice device) => _devices.Add(device);
    public bool Unregister(HardwareCategory category, string name) =>
        _devices.RemoveAll(device => device.Category == category && device.Name == name) > 0;
    public IHardwareDevice? Get(HardwareCategory category, string name) =>
        _devices.FirstOrDefault(d => d.Category == category && d.Name == name);
}

/// <summary>只记录 Start/Reset 事件的假状态机。</summary>
internal sealed class RecordingStateMachine : IStateMachine
{
    public RecordingStateMachine(string state = ResistanceTestStates.Wait) => CurrentState = state;
    public string CurrentState { get; set; }
    public List<string> Events { get; } = [];
    public string Name => "ResistanceTest1";
    public MachineStatus Status => MachineStatus.Stopped;
    public string? LastError => null;
    public IStateMachineContext Context => throw new NotSupportedException();
    public event EventHandler<string>? StateChanged { add { } remove { } }
    public event EventHandler<StateMachineFaultedEventArgs>? Faulted { add { } remove { } }
    public Task StartAsync(string initialState, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task TriggerEventAsync(string eventName, CancellationToken cancellationToken = default)
    {
        Events.Add(eventName);
        return Task.CompletedTask;
    }
    public IReadOnlyList<string> GetAvailableEvents() => [];
    public void Dispose() { }
}

internal sealed class TestStateContext : IStateMachineContext
{
    private readonly Dictionary<string, object> _parameters = new(StringComparer.Ordinal);
    public string StationName => "电阻工位";
    public string CurrentState => string.Empty;
    public IDictionary<string, object> Parameters => _parameters;
    public CancellationToken CancellationToken => CancellationToken.None;
    public T? GetParameter<T>(string key) => _parameters.TryGetValue(key, out object? value) && value is T typed ? typed : default;
    public void SetParameter(string key, object value) => _parameters[key] = value;
}

/// <summary>记录开工校验请求，便于验证模块隔离。</summary>
internal sealed class RecordingValidator(PreTestValidationResult result) : IPreTestValidator
{
    public string ValidatorId => "Recording";
    public bool IsEnabled => true;
    public PreTestValidationRequest? Request { get; private set; }
    public Task<PreTestValidationResult> ValidateAsync(PreTestValidationRequest request, CancellationToken cancellationToken = default)
    {
        Request = request;
        return Task.FromResult(result);
    }
}

/// <summary>安全夹具生命周期脚本；所有状态均可观测。</summary>
internal sealed class RecordingSafetyFixture(bool safe = true, bool dischargeSucceeds = true) : IInsulationSafetyFixture
{
    public bool Safe { get; set; } = safe;
    public bool DischargeSucceeds { get; set; } = dischargeSucceeds;
    public int SafeChecks { get; private set; }
    public int ConnectCount { get; private set; }
    public int DisconnectCount { get; private set; }
    public Task<bool> IsSafeAsync(CancellationToken cancellationToken = default)
    {
        SafeChecks++;
        return Task.FromResult(Safe);
    }
    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ConnectCount++;
        return Task.CompletedTask;
    }
    public Task DisconnectAndDischargeAsync(CancellationToken cancellationToken = default)
    {
        DisconnectCount++;
        return DischargeSucceeds ? Task.CompletedTask : throw new InvalidOperationException("模拟放电失败");
    }
}
