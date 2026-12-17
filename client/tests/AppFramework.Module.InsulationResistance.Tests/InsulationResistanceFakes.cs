using System.Globalization;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;

namespace AppFramework.Module.InsulationResistance.Tests;

/// <summary>共享测试夹具：PLC 整字读写和仪表命令均留在内存，不接触现场设备。</summary>
internal static class InsulationResistanceFakes
{
    public static FakePlcClient CreatePlc() => new();
    public static FakeInstrument CreateInstrument(string payload = "", string typeId = HardwareDeviceTypes.TH2690, string? name = null) =>
        new(payload, typeId, name);
    public static FakeRegistry CreateRegistry(params IHardwareDevice[] devices) => new(devices);

    public static string Frame(double ohms, int errorCode = 0, string? invalidMarker = null) =>
        string.Join(',',
            "1.00E+00", "2.00E-05", "1.00E+01", "1.00E+00", "2026/12/15 10:00:00", "5.00E+00",
            invalidMarker ?? ohms.ToString("E3", CultureInfo.InvariantCulture),
            "1.00E+01", "1.00E+00", "1.00E+00", "1.00E+00", "1.00E+00",
            errorCode.ToString(CultureInfo.InvariantCulture));

    public static InsulationResistanceContext CreateContext(
        InsulationResistanceDefinition definition,
        FakePlcClient plc,
        FakeRegistry registry,
        FakeInstrument? instrument = null,
        PreTestValidationPipeline? validation = null,
        Func<DateTimeOffset>? clock = null)
    {
        FakeInstrument? resolvedInstrument = instrument;
        Th2690InsulationEngine engine = new();
        InsulationResistanceProfileSection section = definition.CreateProfile();
        section.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
        section.Th2690.SampleCount = 1;
        return new InsulationResistanceContext(
            definition, 1, "电阻工位", "P1", resolvedInstrument?.Name ?? string.Empty,
            plc.Name, string.Empty, registry, clock)
        {
            Profile = new AppFramework.Service.Profile.Models.TestProfile
            {
                ProfileName = "P1",
                ModuleId = definition.ModuleId,
                ModuleSection = section
            },
            Runner = new InsulationResistanceSubStationRunner(definition, engine),
            Engine = engine,
            PreTestValidation = validation
        };
    }
}

/// <summary>记录命令并按脚本响应的 TH2690 假仪表；实现自动返回测量协议。</summary>
internal sealed class FakeInstrument : HardwareDeviceBase, ITh2690AutoReturnDevice
{
    private static readonly Dictionary<string, string> DefaultQueries = new(StringComparer.OrdinalIgnoreCase)
    {
        [Th2690Commands.FunctionQuery] = "RES",
        [Th2690Commands.MeasureModeQuery] = "SING",
        [Th2690Commands.InterlockQuery] = "ON",
        [Th2690Commands.GroundModeQuery] = "CCOM",
        [Th2690Commands.CurrentLimitResistorQuery] = "HIGH",
        [Th2690Commands.SourceOffStateQuery] = "HIGHZ",
        [Th2690Commands.SourceRangeQuery] = "1",
        [Th2690Commands.SourceValueQuery] = "5",
        [Th2690Commands.ResistanceRangeQuery] = "1",
        [Th2690Commands.ResistanceSpeedQuery] = "SLOW",
        [Th2690Commands.CalculationModeQuery] = "VM",
        [Th2690Commands.TriggerDelayQuery] = "0",
        [Th2690Commands.SourceStartDelayQuery] = "0",
        [Th2690Commands.IdentityQuery] = "Tonghui,TH2690,000000,1.8"
    };

    private bool _sourceOn;
    private bool _ammeterOn;
    private bool _autoReturnOn;

    public FakeInstrument(string payload, string typeId, string? name = null)
        : base(name ?? $"仪表-{Guid.NewGuid():N}", typeId, "FakeInstrument", HardwareCategory.Instrument)
    {
        Payload = payload;
        if (string.Equals(typeId, HardwareDeviceTypes.TH2690, StringComparison.OrdinalIgnoreCase))
            AutoReturnFrames.Add(InsulationResistanceFakes.Frame(1e9));
    }

    public List<string> SentCommands { get; } = [];
    public List<string> QueriedCommands { get; } = [];
    public int QueryCount { get; private set; }
    public int? FailCommandNumber { get; set; }
    public string Payload { get; set; }
    public Dictionary<string, string> QueryResponses { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> QueryFailuresRemaining { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AutoReturnQueriesUsePayload { get; set; }
    public List<string> AutoReturnFrames { get; } = [];
    public int AutoReturnCalls { get; private set; }
    public int SafetyStopCalls { get; private set; }
    public TimeSpan AutoReturnFrameDelay { get; set; }
    public Exception? AutoReturnException { get; set; }
    public Exception? SafetyStopException { get; set; }

    protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
    {
        string normalized = command.Trim();
        QueriedCommands.Add(normalized);
        QueryCount++;
        if (QueryFailuresRemaining.TryGetValue(normalized, out int remaining) && remaining > 0)
        {
            QueryFailuresRemaining[normalized] = remaining - 1;
            throw new TimeoutException($"模拟查询失败：{normalized}");
        }
        if (QueryResponses.TryGetValue(normalized, out string? configured)) return Task.FromResult(configured);
        if (normalized.Equals(Th2690Commands.FetchAllWithStatusQuery, StringComparison.OrdinalIgnoreCase))
        {
            AutoReturnCalls++;
            if (AutoReturnException is not null) throw AutoReturnException;
            if (AutoReturnQueriesUsePayload) return Task.FromResult(Payload);
            if (AutoReturnFrames.Count == 0) return Task.FromResult(Payload);
            string frame = AutoReturnFrames[Math.Min(AutoReturnCalls - 1, AutoReturnFrames.Count - 1)];
            return Task.FromResult(frame);
        }
        if (normalized.Equals(Th2690Commands.AutoReturnQuery, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(_autoReturnOn ? "ON" : "OFF");
        if (normalized.Equals(Th2690Commands.SourceFunctionQuery, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(_sourceOn ? "ON" : "OFF");
        if (normalized.Equals(Th2690Commands.AmmeterFunctionQuery, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(_ammeterOn ? "ON" : "OFF");
        if (DefaultQueries.TryGetValue(normalized, out string? value)) return Task.FromResult(value);
        return Task.FromResult(Payload);
    }

    public Task SendAsync(string command, CancellationToken cancellationToken = default)
    {
        string normalized = command.Trim();
        SentCommands.Add(normalized);
        if (FailCommandNumber == SentCommands.Count) throw new InvalidOperationException($"模拟第 {SentCommands.Count} 条命令失败");
        if (normalized.Equals("FUNC:SRC ON", StringComparison.OrdinalIgnoreCase)) _sourceOn = true;
        else if (normalized.Equals(Th2690Commands.SourceOff, StringComparison.OrdinalIgnoreCase)) _sourceOn = false;
        else if (normalized.Equals("FUNC:AMMET ON", StringComparison.OrdinalIgnoreCase)) _ammeterOn = true;
        else if (normalized.Equals(Th2690Commands.AmmeterOff, StringComparison.OrdinalIgnoreCase)) _ammeterOn = false;
        else if (normalized.Equals(Th2690Commands.AutoReturnOn, StringComparison.OrdinalIgnoreCase)) _autoReturnOn = true;
        else if (normalized.Equals(Th2690Commands.AutoReturnOff, StringComparison.OrdinalIgnoreCase)) _autoReturnOn = false;
        return Task.CompletedTask;
    }

    public async Task<Th2690AutoReturnOutcome> ExecuteAutoReturnMeasurementAsync(
        Th2690AutoReturnRequest request, Func<string, bool>? onFrame = null, CancellationToken cancellationToken = default)
    {
        AutoReturnCalls++;
        _sourceOn = true;
        _ammeterOn = true;
        _autoReturnOn = true;
        List<string> frames = [];
        try
        {
            if (AutoReturnException is not null) throw AutoReturnException;
            for (int index = 0; index < AutoReturnFrames.Count; index++)
            {
                if (index > 0 && AutoReturnFrameDelay > TimeSpan.Zero)
                    await Task.Delay(AutoReturnFrameDelay, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                string frame = AutoReturnFrames[index];
                frames.Add(frame);
                if (onFrame?.Invoke(frame) == true) break;
            }
            return new Th2690AutoReturnOutcome(frames);
        }
        finally
        {
            _sourceOn = false;
            _ammeterOn = false;
            _autoReturnOn = false;
        }
    }

    public Task ExecuteControlledSafetyStopAsync(CancellationToken cancellationToken = default)
    {
        SafetyStopCalls++;
        _sourceOn = false;
        _ammeterOn = false;
        _autoReturnOn = false;
        if (SafetyStopException is not null) return Task.FromException(SafetyStopException);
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
    public RecordingStateMachine(string state = InsulationResistanceStates.Wait) => CurrentState = state;
    public string CurrentState { get; set; }
    public List<string> Events { get; } = [];
    public string Name => "InsulationResistance1";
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
