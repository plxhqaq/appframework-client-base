using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InsulationResistance.UI;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class Th2690InsulationEngineTests
{
    [Fact]
    public async Task Run_FailsClosedWhenInstrumentIsNotTh2690DriverInstance()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("*IDN?", HardwareDeviceTypes.TH2690);
        InsulationResistanceProfileSection profile = Th2690Profile();

        InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(
            instrument, profile, Station(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("驱动实例", result.Error);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
    }

    [Fact]
    public async Task Run_RejectsWrongInstrumentTypeWithoutCommands()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602);

        InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(
            instrument, Th2690Profile(), Station(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.Contains("不是 TH2690", result.Error);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
    }

    [Fact]
    public void Validate_AcceptsConfirmedRangesAndRejectsUnsafeCombinations()
    {
        InsulationResistanceProfileSection profile = Th2690Profile();
        Assert.Empty(Validate(profile));

        profile.Th2690.SourceVoltageV = 100;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690SourceRange");
        profile.Th2690.SourceRange = 2;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690HighImpedanceRange");
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Interlock");
        profile.Th2690.SourceOffState = Th2690SourceOffState.Normal;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Interlock");
        profile.Th2690.InterlockConfirmed = true;
        Assert.Empty(Validate(profile));

        profile.Th2690.SourceVoltageV = 1001;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Voltage");
    }

    [Fact]
    public void Validate_RejectsUnsupportedEnumsAndInsufficientTimeout()
    {
        InsulationResistanceProfileSection profile = Th2690Profile();
        profile.Th2690.TestSpeed = (Th2690TestSpeed)99;
        profile.Th2690.CurrentLimitResistor = (Th2690CurrentLimitResistor)99;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Speed");
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690CurrentLimit");

        profile = Th2690Profile();
        profile.Th2690.TriggerDelaySeconds = 1;
        profile.Th2690.SourceStartDelaySeconds = 2;
        profile.TriggerTimeoutMs = 3999;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Timeout");
        profile.TriggerTimeoutMs = 4000;
        Assert.Empty(Validate(profile));
    }

    [Fact]
    public async Task Dispatcher_DelegatesValidationLifecycleAndDebugCommandsToActiveEngine()
    {
        LifecycleEngine keithley = new(InsulationResistanceEngineKind.Keithley2602, requiresFixture: true);
        LifecycleEngine th2690 = new(InsulationResistanceEngineKind.Th2690);
        InsulationResistanceEngineDispatcher dispatcher = new(keithley, th2690);
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        InsulationResistanceProfileSection profile = Th2690Profile();
        InsulationResistanceSubStation station = Station();

        Assert.Empty(dispatcher.ValidateProfile(profile));
        Assert.False(dispatcher.RequiresSafetyFixtureFor(profile));
        await dispatcher.PrepareAsync(instrument, profile, station);
        await dispatcher.RunAsync(instrument, profile, station);
        await dispatcher.ReleaseAsync(instrument, profile, station);

        Assert.Equal(["Prepare", "Run", "Release"], th2690.Calls);
        Assert.Empty(keithley.Calls);
        Assert.Contains(dispatcher.GetDebugCommands(), command => command.Command == "STUB-Th2690");
        Assert.Contains(dispatcher.GetDebugCommands(), command => command.Command == "STUB-Keithley2602");
        InsulationResistanceDebugCommand activeCommand = Assert.Single(dispatcher.GetDebugCommandsFor(profile));
        Assert.Equal("STUB-Th2690", activeCommand.Command);
    }

    [Fact]
    public async Task Dispatcher_SafetyCapabilitiesFollowSelectedProfile()
    {
        InsulationResistanceEngineDispatcher dispatcher = new(
            new Keithley2602InsulationEngine(new RecordingSafetyFixture()),
            new Th2690InsulationEngine());
        InsulationResistanceProfileSection th2690 = Th2690Profile();
        InsulationResistanceProfileSection keithley = InsulationResistanceDefinition.Instance.CreateProfile();

        Assert.True(dispatcher.RequiresSafetyConfirmationFor(th2690));
        Assert.True(dispatcher.LatchesSafetyFaultFor(th2690));
        Assert.True(dispatcher.IsSafetyFixtureConfiguredFor(th2690));
        Assert.True(await dispatcher.IsSafetyRecoveredAsync(th2690));
        Assert.True(dispatcher.RequiresSafetyConfirmationFor(keithley));
        Assert.True(dispatcher.LatchesSafetyFaultFor(keithley));
        Assert.True(dispatcher.RequiresSafetyFixtureFor(keithley));
    }

    [Fact]
    public void Context_ResolvesInstrumentMatchingSelectedEngine()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument keithley = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.Keithley2602);
        FakeInstrument th2690 = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, keithley, th2690), clock: () => now);
        context.Profile!.ModuleSection = Th2690Profile();

        Assert.Same(th2690, context.ResolveInstrument());
        now += TimeSpan.FromSeconds(2);
        context.Profile.ModuleSection = InsulationResistanceDefinition.Instance.CreateProfile();
        Assert.Same(keithley, context.ResolveInstrument());
    }

    private static IReadOnlyList<SectionValidationError> Validate(InsulationResistanceProfileSection profile) =>
        InsulationResistanceSectionValidator.ValidateProfile(profile, InsulationResistanceDefinition.Instance,
            new InsulationResistanceEngineDispatcher(new Keithley2602InsulationEngine(), new Th2690InsulationEngine()));

    private static InsulationResistanceProfileSection Th2690Profile()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.EngineKind = InsulationResistanceEngineKind.Th2690;
        return profile;
    }

    private static InsulationResistanceSubStation Station() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };

    private sealed class LifecycleEngine(InsulationResistanceEngineKind kind, bool requiresFixture = false) : IInsulationResistanceEngine
    {
        public List<string> Calls { get; } = [];
        public bool RequiresSafetyFixture => requiresFixture;
        public bool IsSafetyFixtureConfigured => true;
        public IReadOnlyList<SectionValidationError> ValidateProfile(InsulationResistanceProfileSection profile) =>
            profile.EngineKind == kind ? [] : [new("WrongEngine", nameof(profile.EngineKind))];
        public Task PrepareAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
            InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Prepare");
            return Task.CompletedTask;
        }
        public Task ReleaseAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
            InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Release");
            return Task.CompletedTask;
        }
        public Task<InsulationResistanceRunResult> RunAsync(IInstrumentDevice instrument,
            InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("Run");
            return Task.FromResult(InsulationResistanceEngineSupport.Failure(profile, subStation, "stub", DateTimeOffset.Now));
        }
        public IReadOnlyList<InsulationResistanceDebugCommand> GetDebugCommands() => [new($"STUB-{kind}", false)];
    }
}
