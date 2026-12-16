using AppFramework.Core.Config.Model.Configuration;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Testing;

namespace AppFramework.Module.Capacitance.Tests;

/// <summary>共享测试夹具：PLC 整字读写和仪表命令均留在内存，不接触现场设备。</summary>
internal static class CapacitanceFakes
{
    public static FakePlcClient CreatePlc() => new();
    public static FakeInstrument CreateInstrument(string payload, string typeId = "LcrSerial", string? name = null) =>
        new(payload, typeId, name);
    public static FakeRegistry CreateRegistry(params IHardwareDevice[] devices) => new(devices);

    public static CapacitanceContext CreateContext(
        CapacitanceDefinition definition,
        FakePlcClient plc,
        FakeRegistry registry,
        FakeInstrument? instrument = null,
        PreTestValidationPipeline? validation = null,
        Func<DateTimeOffset>? clock = null)
    {
        ICapacitanceEngine engine = new LcrSerialEngine();
        return new CapacitanceContext(
            definition, 1, "电容工位", "P1", instrument?.Name ?? string.Empty,
            plc.Name, string.Empty, registry, clock)
        {
            Profile = new AppFramework.Service.Profile.Models.TestProfile
            {
                ProfileName = "P1",
                ModuleId = definition.ModuleId,
                ModuleSection = definition.CreateProfile()
            },
            Runner = new CapacitanceSubStationRunner(definition, engine),
            Engine = engine,
            PreTestValidation = validation
        };
    }
}

/// <summary>记录命令并按脚本返回响应的假仪表。</summary>
internal sealed class FakeInstrument(string payload, string typeId, string? name = null)
    : HardwareDeviceBase(name ?? $"仪表-{Guid.NewGuid():N}", typeId, "FakeInstrument", HardwareCategory.Instrument), IInstrumentDevice
{
    private string _frequency = "1.000000E+03";
    private string _voltage = "1.000000E+00";
    private string _function = "CPD";
    private string _autoRange = "1";
    private string _range = "1.000000E+03";
    private string _aperture = "MED";
    private string _triggerSource = "BUS";

    public List<string> SentCommands { get; } = [];
    public List<string> QueriedCommands { get; } = [];
    public Dictionary<string, string> Responses { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int QueryCount { get; private set; }
    public int? FailCommandNumber { get; set; }
    public string Payload { get; set; } = payload;

    protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
    {
        QueriedCommands.Add(command);
        QueryCount++;
        if (Responses.TryGetValue(command, out string? response)) return Task.FromResult(response);
        if (string.Equals(command, "FETC?", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(Payload);
        string state = command.ToUpperInvariant() switch
        {
            "FREQ?" => _frequency,
            "VOLT?" => _voltage,
            "FUNC:IMP?" => _function,
            "FUNC:IMP:RANG:AUTO?" => _autoRange,
            "FUNC:IMP:RANG?" => _range,
            "APER?" => _aperture,
            "TRIG:SOUR?" => _triggerSource,
            "*IDN?" => "FAKE-LCR",
            _ => Payload
        };
        return Task.FromResult(state);
    }

    public Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        SentCommands.Add(command);
        if (FailCommandNumber == SentCommands.Count) throw new InvalidOperationException($"模拟第 {SentCommands.Count} 条命令失败");
        string text = command.Trim();
        if (text.StartsWith("FREQ ", StringComparison.OrdinalIgnoreCase)) _frequency = text[5..].Trim();
        else if (text.StartsWith("VOLT ", StringComparison.OrdinalIgnoreCase)) _voltage = text[5..].Trim();
        else if (text.StartsWith("FUNC:IMP:RANG:AUTO ", StringComparison.OrdinalIgnoreCase))
            _autoRange = text.EndsWith("ON", StringComparison.OrdinalIgnoreCase) ? "1" : "0";
        else if (text.StartsWith("FUNC:IMP:RANG ", StringComparison.OrdinalIgnoreCase))
            _range = text[14..].Trim().TrimEnd('O', 'H', 'M', 'o', 'h', 'm');
        else if (text.StartsWith("FUNC:IMP ", StringComparison.OrdinalIgnoreCase)) _function = text[9..].Trim();
        else if (text.StartsWith("APER ", StringComparison.OrdinalIgnoreCase)) _aperture = text[5..].Trim();
        else if (text.StartsWith("TRIG:SOUR ", StringComparison.OrdinalIgnoreCase)) _triggerSource = text[10..].Trim();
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
    public RecordingStateMachine(string state = CapacitanceStates.Wait) => CurrentState = state;
    public string CurrentState { get; set; }
    public List<string> Events { get; } = [];
    public string Name => "Capacitance1";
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
