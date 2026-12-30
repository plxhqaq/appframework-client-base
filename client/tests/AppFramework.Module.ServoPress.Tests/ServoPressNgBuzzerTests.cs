// ============================================================================
//  文件：ServoPressNgBuzzerTests.cs
//  说明：NG 蜂鸣器链路测试：
//        · 工厂回归（未连接 bug①）：CreateStationContext 必须把 IHardwareRegistry
//          灌进上下文，绑定压机实例后 Context.Transport 解析为设备传输；
//        · 档案段 Normalize：默认值、非法输出点重置、时长钳位；
//        · CompletedState.ExecuteAsync：总结果 NG 才向 P5 输出功能寄存器写 0x10
//          强制触发、到时/取消后写回原值；OK 或未配置不动作。
// ============================================================================

using System.Text.Json;
using AppFramework.Core.Config.Service;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Module.ServoPress.States;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressNgBuzzerTests
{
    // ===== 工厂回归：注册表必须注入上下文（压机分支「未连接」根因） =====

    [Fact]
    public void Factory_CreateStationContext_ResolvesTransportFromHardwareRegistry()
    {
        FakeServoPressTransport transport = new();
        FakeServoPressDevice device = new(transport, "Press1");
        ServoPressStateMachineFactory factory = new(
            new FakeProfileManager(),
            new FakeStateMachineManager(),
            new FakePlcManager(),
            ConfigManager.Instance,
            new FakeHardwareRegistry(device));

        ServoPressContext context = factory.CreateStationContext("Station1", 1, null, null, "Press1");

        Assert.NotNull(context.Transport);
        Assert.True(context.Transport!.IsConnected);
        Assert.Same(transport, context.Transport);
    }

    // ===== 档案段 Normalize =====

    [Fact]
    public void Section_NgBuzzerDefaults_DisabledWithOneSecondHold()
    {
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();

        Assert.Equal(string.Empty, section.NgBuzzerOutputCode);
        Assert.Equal(1000, section.NgBuzzerDurationMs);
        Assert.Equal(12, ServoPressStationSection.NgBuzzerOutputCodes.Count);
        Assert.Equal("P5-97", ServoPressStationSection.NgBuzzerOutputCodes[0]);
        Assert.Equal("P5-108", ServoPressStationSection.NgBuzzerOutputCodes[11]);
    }

    [Fact]
    public void Section_Normalize_ClearsUnknownBuzzerCodeAndClampsDuration()
    {
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.NgBuzzerOutputCode = "P5-90";
        section.NgBuzzerDurationMs = 10;
        section.Normalize();
        Assert.Equal(string.Empty, section.NgBuzzerOutputCode);
        Assert.Equal(100, section.NgBuzzerDurationMs);

        section.NgBuzzerOutputCode = "G0-02";
        section.NgBuzzerDurationMs = 999999;
        section.Normalize();
        Assert.Equal(string.Empty, section.NgBuzzerOutputCode);
        Assert.Equal(60000, section.NgBuzzerDurationMs);

        section.NgBuzzerOutputCode = "P5-102";
        section.Normalize();
        Assert.Equal("P5-102", section.NgBuzzerOutputCode);
    }

    // ===== CompletedState 触发行为 =====

    [Fact]
    public async Task CompletedState_OverallNg_ForcesOutputThenRestoresOriginal()
    {
        ServoPressRegisterDescriptor descriptor = ServoPressRegisterCatalog.Find("P5-102")!;
        ushort original = 0x05;
        (ServoPressContext context, FakeServoPressTransport transport) =
            CreateBuzzerContext("P5-102", durationMs: 100, evaluation: Evaluate(overallOk: false));
        transport.SetRegister(descriptor.Address, original);
        CompletedState state = new(context);

        await state.ExecuteAsync(null!, CancellationToken.None);

        (int Start, ushort[] Values)[] writes = transport.WriteBlockLog
            .Where(w => w.Start == descriptor.Address).Select(w => (w.Start, w.Values)).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Equal([0x10], writes[0].Values);
        Assert.Equal([original], writes[1].Values);
        Assert.Equal(original, transport.GetRegister(descriptor.Address));
    }

    [Fact]
    public async Task CompletedState_OverallOk_DoesNotTouchBuzzerRegister()
    {
        (ServoPressContext context, FakeServoPressTransport transport) =
            CreateBuzzerContext("P5-102", durationMs: 100, evaluation: Evaluate(overallOk: true));
        CompletedState state = new(context);

        await state.ExecuteAsync(null!, CancellationToken.None);

        Assert.Empty(transport.WriteBlockLog);
    }

    [Fact]
    public async Task CompletedState_BuzzerNotConfigured_DoesNotTouchRegisters()
    {
        (ServoPressContext context, FakeServoPressTransport transport) =
            CreateBuzzerContext(string.Empty, durationMs: 100, evaluation: Evaluate(overallOk: false));
        CompletedState state = new(context);

        await state.ExecuteAsync(null!, CancellationToken.None);

        Assert.Empty(transport.WriteBlockLog);
    }

    [Fact]
    public async Task CompletedState_CancelledDuringBuzzerHold_StillRestoresOriginal()
    {
        ServoPressRegisterDescriptor descriptor = ServoPressRegisterCatalog.Find("P5-102")!;
        ushort original = 0x03;
        (ServoPressContext context, FakeServoPressTransport transport) =
            CreateBuzzerContext("P5-102", durationMs: 30000, evaluation: Evaluate(overallOk: false));
        transport.SetRegister(descriptor.Address, original);
        CompletedState state = new(context);
        using CancellationTokenSource cts = new(50);

        await state.ExecuteAsync(null!, cts.Token);

        Assert.Equal(original, transport.GetRegister(descriptor.Address));
    }

    // ===== 组装辅助 =====

    private static ServoPressEvaluation Evaluate(bool overallOk) => new(
        new GraphExecutionResult { OverallOk = overallOk },
        overallOk ? ServoPressPressResult.Ok : ServoPressPressResult.Ng,
        NgCode: overallOk ? 0 : 18,
        PressReason: string.Empty,
        SoftwareJudgmentApplied: false,
        JudgeSource: "test",
        MaxPressureKg: 0,
        FinalPressureKg: 0,
        StableValuesFromPressRegisters: false,
        PeakTorquePercent: 0,
        TaskDurationMs: 0);

    private static (ServoPressContext Context, FakeServoPressTransport Transport) CreateBuzzerContext(
        string buzzerCode, int durationMs, ServoPressEvaluation? evaluation)
    {
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.NgBuzzerOutputCode = buzzerCode;
        section.NgBuzzerDurationMs = durationMs;
        section.AutoZeroDriftEnabled = false;

        FakeServoPressTransport transport = new();
        FakeServoPressDevice device = new(transport, "Press1")
        {
            ParametersJson = JsonSerializer.Serialize(section)
        };
        ServoPressContext context = new(
            stationNumber: 1,
            stationName: "Station1",
            profileName: string.Empty,
            plcClientName: null,
            servoPressName: "Press1",
            plcManager: new FakePlcManager(),
            configManager: ConfigManager.Instance,
            hardwareRegistry: new FakeHardwareRegistry(device));
        context.LastEvaluation = evaluation;
        return (context, transport);
    }

    private sealed class FakePlcManager : IPlcManager
    {
        public IPlcClient Get(string name) => throw new NotSupportedException();
        public IPlcClient? GetOrDefault(string name) => null;
        public IReadOnlyDictionary<string, IPlcClient> GetAll() => new Dictionary<string, IPlcClient>();
        public Task ConnectAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeHardwareRegistry(IHardwareDevice device) : IHardwareRegistry
    {
        public IReadOnlyList<IHardwareDevice> Devices { get; } = [device];
        public event EventHandler<IHardwareDevice>? DeviceAdded { add { } remove { } }
        public event EventHandler<IHardwareDevice>? DeviceRemoved { add { } remove { } }
        public void Register(IHardwareDevice item) { }
        public bool Unregister(HardwareCategory category, string name) => false;
        public IHardwareDevice? Get(HardwareCategory category, string name) =>
            Devices.FirstOrDefault(d => d.Category == category && d.Name == name);
    }

    private sealed class FakeProfileManager : IProfileManager
    {
        public string ProfilesDirectory => string.Empty;
#pragma warning disable CS0067
        public event EventHandler? ProfilesChanged;
#pragma warning restore CS0067
        public IReadOnlyList<string> GetAllProfileNames() => [];
        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) => [];
        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) => [];
        public TestProfile? GetProfile(string name) => null;
        public void SaveProfile(TestProfile profile) { }
        public TestProfile Create(string moduleId, string name) => throw new NotSupportedException();
        public bool DeleteProfile(string name) => false;
        public bool Exists(string name) => false;
        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => [];
        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) { }
    }

    private sealed class FakeStateMachineManager : IStateMachineManager
    {
        private readonly Dictionary<string, IStateMachine> _machines = [];
        public void Register(IStateMachine stateMachine) => _machines[stateMachine.Name] = stateMachine;
        public IStateMachine Get(string name) => _machines[name];
        public IStateMachine? GetOrDefault(string name) => _machines.TryGetValue(name, out IStateMachine? machine) ? machine : null;
        public IReadOnlyDictionary<string, IStateMachine> GetAll() => _machines;
        public Task StartAllAsync(string initialState, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
