using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.UI;
using AppFramework.Module.EcgResistance.UI;
using AppFramework.Module.InsulationResistance.UI;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.Testing;

namespace AppFramework.Module.ResistanceTest.Tests;

public sealed class ResistanceTestEngineTests
{
    [Theory]
    [InlineData("1pF", 1e-12)]
    [InlineData("1000nF", 1e-6)]
    [InlineData("C=2.5uF", 2.5e-6)]
    [InlineData("+3.2mF", 3.2e-3)]
    [InlineData("4.25F", 4.25)]
    [InlineData("1e-3 F", 1e-3)]
    public void LcrParser_ConvertsUnitsToFarads(string response, double expected)
    {
        Assert.True(LcrResponseParser.TryParseFarads(response, out double actual, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, actual, 12);
    }

    [Theory]
    [InlineData("")]
    [InlineData("OK")]
    [InlineData("1ohm")]
    [InlineData("NaN F")]
    public void LcrParser_RejectsMissingOrNonCapacitanceValues(string response)
        => Assert.False(LcrResponseParser.TryParseFarads(response, out _, out _));

    [Theory]
    [InlineData(true, "QueryCommand")]
    [InlineData(false, "SetupCommands")]
    public async Task LcrBlankCommands_FailClosed_WithoutSendingAnything(bool queryMissing, string expectedMember)
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1nF");
        await instrument.ConnectAsync();
        ResistanceTestProfileSection profile = CapacitanceProfile();
        if (queryMissing) profile.QueryCommand = "  ";
        else profile.SetupCommands = [" "];

        LcrSerialEngine engine = new();
        ResistanceTestRunResult result = await engine.RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
        Assert.Contains(engine.ValidateProfile(profile), error => error.Member == expectedMember);
    }

    [Fact]
    public async Task LcrEngine_UsesConfiguredCommands_AndStoresFarads()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("C=1.25e-6F");
        await instrument.ConnectAsync();
        ResistanceTestProfileSection profile = CapacitanceProfile();
        profile.SetupCommands = ["FREQ 1000", "FUNC:IMP CP"];
        profile.QueryCommand = "FETC?";

        ResistanceTestRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Ok, result.Outcome);
        Assert.Equal(["FREQ 1000", "FUNC:IMP CP", "CHAN1", "*TRG"], instrument.SentCommands);
        Assert.Equal(1, instrument.QueryCount);
        Assert.Equal(1.25e-6, Assert.Single(result.Readings).RawValue);
        Assert.Equal(1.25e-6, result.Readings[0].Value);
    }

    [Theory]
    [InlineData("+1e-6,5", 5_000_000d)]
    public async Task Keithley_UsesSensedVoltageAndFixed5V(string response, double expectedResistance)
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument(response, "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        ResistanceTestRunResult result = await new Keithley2602InsulationEngine(fixture).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Ok, result.Outcome);
        Assert.Equal(expectedResistance, Assert.Single(result.Readings).Value);
        Assert.Equal(expectedResistance, result.Readings[0].RawValue);
        Assert.Contains(",5", result.Readings[0].RawResponse);
        Assert.Contains("smua.source.levelv = 5", string.Join('\n', instrument.SentCommands));
        Assert.Contains(Keithley2602Commands.Energize(profile), instrument.SentCommands);
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
    }

    [Theory]
    [InlineData(1, "smua")]
    [InlineData(2, "smub")]
    public async Task Keithley_SelectedSourceMeterChannelControlsConfigureEnergizeAndSample(int serialChannel, string smu)
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SerialChannel = serialChannel;
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        ResistanceTestRunResult result = await new Keithley2602InsulationEngine(fixture).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Ok, result.Outcome);
        Assert.Contains($"{smu}.source.levelv = 5", string.Join('\n', instrument.SentCommands));
        Assert.Contains($"{smu}.output = {smu}.OUTPUT_ON", instrument.SentCommands);
        Assert.Contains($"{smu}.measure.iv()", string.Join('\n', instrument.QueriedCommands));
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void KeithleyConfigure_RejectsUnsupportedSourceMeterChannel(int serialChannel)
    {
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SerialChannel = serialChannel;
        Assert.Throws<InvalidOperationException>(() => Keithley2602Commands.Configure(profile));
        Assert.Contains(new Keithley2602InsulationEngine().ValidateProfile(profile),
            error => error.Key == "RT_Err_SerialChannel");
    }

    [Fact]
    public void KeithleyConfigure_RejectsAnyVoltageOtherThan5V()
    {
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.TestVoltage = 10;
        Assert.Throws<InvalidOperationException>(() => Keithley2602Commands.Configure(profile));
        Assert.Contains(new Keithley2602InsulationEngine().ValidateProfile(profile),
            error => error.Key == "RT_Err_Fixed5V");
    }

    [Theory]
    [InlineData("garbage,5")]
    [InlineData("1e-6,4")]
    [InlineData("1e-2,5")]
    [InlineData("0,5")]
    public async Task KeithleyInvalidSample_ReturnsInvalidAndAlwaysSafeOff(string response)
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument(response, "Keithley2602");
        await instrument.ConnectAsync();
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        ResistanceTestRunResult result = await new Keithley2602InsulationEngine(new RecordingSafetyFixture()).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.All(result.Readings, reading => Assert.False(reading.IsOk));
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
    }

    [Fact]
    public async Task KeithleyMissingFixture_DoesNotSendOutputOn()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();

        ResistanceTestRunResult result = await new Keithley2602InsulationEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
    }

    [Fact]
    public async Task EcgEngine_ConfiguresScanLimitsAndChannelStates()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("CH1,100,+01;CH2,100,-01", "TH2518A30");
        await instrument.ConnectAsync();
        ResistanceTestProfileSection profile = EcgResistanceDefinition.Instance.CreateProfile();
        profile.Channels[0].UpperLimit = 200;
        profile.Channels[0].LowerLimit = 50;
        profile.Channels[1].Enabled = true;
        ResistanceTestSubStation station = new()
        {
            Name = "工位1",
            AddressStart = 300,
            FirstChannel = 1,
            ChannelCount = 2,
            Enabled = true
        };

        ResistanceTestRunResult result = await new EcgResistanceEngine().RunAsync(
            instrument, profile, station, CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Ng, result.Outcome);
        Assert.Equal(2, result.Readings.Count);
        Assert.True(result.Readings[0].IsOk);
        Assert.False(result.Readings[1].IsOk);
        Assert.Contains(Th2518A30Commands.ComparatorMode("ABS"), instrument.SentCommands);
        Assert.Contains(Th2518A30Commands.ScanMode, instrument.SentCommands);
        Assert.Contains(Th2518A30Commands.ChannelLimit(1, "ABS", true, 200), instrument.SentCommands);
        Assert.Contains(Th2518A30Commands.ChannelLimit(1, "ABS", false, 50), instrument.SentCommands);
        Assert.Contains(Th2518A30Commands.ChannelState(1, true), instrument.SentCommands);
        Assert.Contains(Th2518A30Commands.ChannelState(2, true), instrument.SentCommands);
        Assert.Equal(1, instrument.QueryCount);
    }

    [Fact]
    public async Task EcgEngine_DisablesChannelsOutsideSubstationWindow()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("CH1,100,+01", "TH2518A30");
        await instrument.ConnectAsync();
        ResistanceTestProfileSection profile = EcgResistanceDefinition.Instance.CreateProfile();
        ResistanceTestSubStation station = new()
        {
            Name = "工位1",
            AddressStart = 300,
            FirstChannel = 1,
            ChannelCount = 1,
            Enabled = true
        };

        ResistanceTestRunResult result = await new EcgResistanceEngine().RunAsync(
            instrument, profile, station, CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Ok, result.Outcome);
        Assert.Contains(Th2518A30Commands.ChannelState(1, true), instrument.SentCommands);
        for (int channel = 2; channel <= 16; channel++)
            Assert.True(instrument.SentCommands.Contains(Th2518A30Commands.ChannelState(channel, false)),
                string.Join('\n', instrument.SentCommands));
    }

    [Fact]
    public async Task KeithleyInvalidProfile_DoesNotClaimSafetyConfirmedOrSendCommands()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.TestVoltage = 10;

        ResistanceTestRunResult result = await new Keithley2602InsulationEngine(new RecordingSafetyFixture()).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
    }

    [Theory]
    [InlineData(1, "初始 SafeOff")]
    [InlineData(4, "最终 SafeOff")]
    public async Task KeithleySafeOffFailure_ReturnsInvalidWithoutSafetyConfirmation(int failedCommand, string expectedError)
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        instrument.FailCommandNumber = failedCommand;
        ResistanceTestProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        ResistanceTestRunResult result = await new Keithley2602InsulationEngine(new RecordingSafetyFixture()).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains(expectedError, result.Error);
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
        if (failedCommand == 1)
        {
            Assert.DoesNotContain(Keithley2602Commands.Configure(profile), instrument.SentCommands);
            Assert.DoesNotContain(Keithley2602Commands.Energize(profile), instrument.SentCommands);
        }
        else
        {
            Assert.Single(result.Readings);
        }
    }

    [Fact]
    public void ResultComposer_UnconfirmedSafetyCannotProduceSuccessfulItem()
    {
        ResistanceTestProfileSection profile = CapacitanceProfile();
        ResistanceTestRunResult result = EngineResult(profile, ResistanceTestOutcome.Ok, safetyConfirmed: false);

        GraphExecutionResult graph = ResistanceTestResultComposer.Compose(result, CapacitanceDefinition.Instance);

        Assert.False(graph.OverallOk);
        Assert.False(Assert.Single(graph.ItemResults).IsSuccess);
    }

    [Fact]
    public async Task Runner_PreparesRunsAndReleasesForEveryNgAttempt()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1nF");
        ResistanceTestProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, ResistanceTestOutcome.Ng), EngineResult(profile, ResistanceTestOutcome.Ok)]);
        ResistanceTestSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        ResistanceTestRunResult result = await runner.RunAsync(instrument: instrument, profile: profile,
            subStation: profileStation(), ngRetryCount: 1);

        Assert.Equal(ResistanceTestOutcome.Ok, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["Prepare", "Run", "Release", "Prepare", "Run", "Release"], engine.Calls);
    }

    [Fact]
    public async Task Runner_UnconfirmedSafetyStopsRetriesLatchesFaultAndRequiresRecovery()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1nF");
        ResistanceTestProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, ResistanceTestOutcome.Ng, safetyConfirmed: false)])
        {
            RequiresSafetyConfirmation = true,
            LatchesSafetyFault = true,
            RecoverySafe = false
        };
        ResistanceTestSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        ResistanceTestRunResult first = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);
        ResistanceTestRunResult second = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);

        Assert.False(first.SafetyConfirmed);
        Assert.Equal(1, first.Attempts);
        Assert.True(runner.IsSafetyFaulted);
        Assert.False(second.SafetyConfirmed);
        Assert.Equal(["Prepare", "Run", "Release"], engine.Calls);
        Assert.False(await runner.ResetSafetyFaultAsync(profile, instrument));
        Assert.True(runner.IsSafetyFaulted);
        engine.RecoverySafe = true;
        Assert.True(await runner.ResetSafetyFaultAsync(profile, instrument));
        Assert.False(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ReleaseFailurePreservesReadingsAndLatchesFault()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1nF");
        ResistanceTestProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, ResistanceTestOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败"
        };
        ResistanceTestSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        ResistanceTestRunResult result = await runner.RunAsync(profile, profileStation(), instrument);

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Equal(1, result.Attempts);
        Assert.Single(result.Readings);
        Assert.Contains("模拟放电失败", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ReleaseTimeoutLatchesFaultWithoutWaitingForEngine()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1nF");
        ResistanceTestProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, ResistanceTestOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            Release = _ => new TaskCompletionSource().Task
        };
        ResistanceTestSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        ResistanceTestRunResult result = await runner.RunAsync(profile, profileStation(), instrument)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("释放超时", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ConcurrentCallerRechecksLatchedFaultInsideCommandGate()
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1nF");
        ResistanceTestProfileSection profile = CapacitanceProfile();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LifecycleEngine engine = new([EngineResult(profile, ResistanceTestOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败",
            Run = async () =>
            {
                entered.SetResult();
                await release.Task;
            }
        };
        ResistanceTestSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);
        Task<ResistanceTestRunResult> first = runner.RunAsync(profile, profileStation(), instrument);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<ResistanceTestRunResult> second = runner.RunAsync(profile, profileStation(), instrument);
        release.SetResult();

        ResistanceTestRunResult[] results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.False(result.SafetyConfirmed));
        Assert.Equal(["Prepare", "Run", "Release"], engine.Calls);
    }

    private static ResistanceTestRunResult EngineResult(ResistanceTestProfileSection profile,
        ResistanceTestOutcome outcome, bool safetyConfirmed = true)
    {
        ResistanceTestChannelConfig channel = profile.Channels[0];
        return new("工位1", string.Empty, DateTimeOffset.Now, DateTimeOffset.Now,
            [new ResistanceTestReading(1, "CH1", 1e-6, 1e-6, channel.LowerLimit, channel.UpperLimit,
                outcome == ResistanceTestOutcome.Ok, Error: outcome == ResistanceTestOutcome.Ok ? null : "stub")],
            outcome, SafetyConfirmed: safetyConfirmed);
    }

    private sealed class LifecycleEngine(IReadOnlyList<ResistanceTestRunResult> results) : IResistanceTestEngine
    {
        private int _index;
        public List<string> Calls { get; } = [];
        public bool RequiresSafetyConfirmation { get; init; }
        public bool LatchesSafetyFault { get; init; }
        public bool RecoverySafe { get; set; } = true;
        public string? ReleaseError { get; init; }
        public Func<Task>? Run { get; init; }
        public Func<CancellationToken, Task>? Release { get; init; }
        public IReadOnlyList<SectionValidationError> ValidateProfile(ResistanceTestProfileSection profile) => [];
        public Task PrepareAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
            ResistanceTestSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Prepare");
            return Task.CompletedTask;
        }
        public Task ReleaseAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
            ResistanceTestSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Release");
            if (Release is not null) return Release(cancellationToken);
            return ReleaseError is null ? Task.CompletedTask : throw new InvalidOperationException(ReleaseError);
        }
        public async Task<ResistanceTestRunResult> RunAsync(IInstrumentDevice instrument,
            ResistanceTestProfileSection profile, ResistanceTestSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("Run");
            if (Run is not null) await Run();
            return results[Math.Min(_index++, results.Count - 1)];
        }
        public Task<bool> IsSafetyRecoveredAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(RecoverySafe);
    }

    private static ResistanceTestProfileSection CapacitanceProfile()
    {
        ResistanceTestProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.SetupCommands = ["FREQ?"];
        profile.QueryCommand = "FETC?";
        return profile;
    }

    private static ResistanceTestSubStation profileStation() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };
}
