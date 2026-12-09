using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InsulationResistance.UI;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceEngineTests
{
    [Theory]
    [InlineData("+1e-6,5", 5_000_000d)]
    public async Task Keithley_UsesSensedVoltageAndFixed5V(string response, double expectedResistance)
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument(response, "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        InsulationResistanceRunResult result = await new Keithley2602InsulationEngine(fixture).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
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
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SerialChannel = serialChannel;
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        InsulationResistanceRunResult result = await new Keithley2602InsulationEngine(fixture).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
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
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SerialChannel = serialChannel;
        Assert.Throws<InvalidOperationException>(() => Keithley2602Commands.Configure(profile));
        Assert.Contains(new Keithley2602InsulationEngine().ValidateProfile(profile),
            error => error.Key == "RT_Err_SerialChannel");
    }

    [Fact]
    public void KeithleyConfigure_RejectsAnyVoltageOtherThan5V()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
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
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument(response, "Keithley2602");
        await instrument.ConnectAsync();
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        InsulationResistanceRunResult result = await new Keithley2602InsulationEngine(new RecordingSafetyFixture()).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.All(result.Readings, reading => Assert.False(reading.IsOk));
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
    }

    [Fact]
    public async Task KeithleyMissingFixture_DoesNotSendOutputOn()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();

        InsulationResistanceRunResult result = await new Keithley2602InsulationEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
    }

    [Fact]
    public async Task KeithleyInvalidProfile_DoesNotClaimSafetyConfirmedOrSendCommands()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.TestVoltage = 10;

        InsulationResistanceRunResult result = await new Keithley2602InsulationEngine(new RecordingSafetyFixture()).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
    }

    [Theory]
    [InlineData(1, "初始 SafeOff")]
    [InlineData(4, "最终 SafeOff")]
    public async Task KeithleySafeOffFailure_ReturnsInvalidWithoutSafetyConfirmation(int failedCommand, string expectedError)
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        instrument.FailCommandNumber = failedCommand;
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;

        InsulationResistanceRunResult result = await new Keithley2602InsulationEngine(new RecordingSafetyFixture()).RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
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
        InsulationResistanceProfileSection profile = InsulationProfile();
        InsulationResistanceRunResult result = EngineResult(profile, InsulationResistanceOutcome.Ok, safetyConfirmed: false);

        GraphExecutionResult graph = InsulationResistanceResultComposer.Compose(result, InsulationResistanceDefinition.Instance);

        Assert.False(graph.OverallOk);
        Assert.False(Assert.Single(graph.ItemResults).IsSuccess);
    }

    [Fact]
    public async Task Runner_PreparesRunsAndReleasesForEveryNgAttempt()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1nF");
        InsulationResistanceProfileSection profile = InsulationProfile();
        LifecycleEngine engine = new([EngineResult(profile, InsulationResistanceOutcome.Ng), EngineResult(profile, InsulationResistanceOutcome.Ok)]);
        InsulationResistanceSubStationRunner runner = new(InsulationResistanceDefinition.Instance, engine);

        InsulationResistanceRunResult result = await runner.RunAsync(instrument: instrument, profile: profile,
            subStation: profileStation(), ngRetryCount: 1);

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["Prepare", "Run", "Release", "Prepare", "Run", "Release"], engine.Calls);
    }

    [Fact]
    public async Task Runner_UnconfirmedSafetyStopsRetriesLatchesFaultAndRequiresRecovery()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1nF");
        InsulationResistanceProfileSection profile = InsulationProfile();
        LifecycleEngine engine = new([EngineResult(profile, InsulationResistanceOutcome.Ng, safetyConfirmed: false)])
        {
            RequiresSafetyConfirmation = true,
            LatchesSafetyFault = true,
            RecoverySafe = false
        };
        InsulationResistanceSubStationRunner runner = new(InsulationResistanceDefinition.Instance, engine);

        InsulationResistanceRunResult first = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);
        InsulationResistanceRunResult second = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);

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
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1nF");
        InsulationResistanceProfileSection profile = InsulationProfile();
        LifecycleEngine engine = new([EngineResult(profile, InsulationResistanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败"
        };
        InsulationResistanceSubStationRunner runner = new(InsulationResistanceDefinition.Instance, engine);

        InsulationResistanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Equal(1, result.Attempts);
        Assert.Single(result.Readings);
        Assert.Contains("模拟放电失败", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ReleaseTimeoutLatchesFaultWithoutWaitingForEngine()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1nF");
        InsulationResistanceProfileSection profile = InsulationProfile();
        LifecycleEngine engine = new([EngineResult(profile, InsulationResistanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            Release = _ => new TaskCompletionSource().Task
        };
        InsulationResistanceSubStationRunner runner = new(InsulationResistanceDefinition.Instance, engine);

        InsulationResistanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("释放超时", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ConcurrentCallerRechecksLatchedFaultInsideCommandGate()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1nF");
        InsulationResistanceProfileSection profile = InsulationProfile();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LifecycleEngine engine = new([EngineResult(profile, InsulationResistanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败",
            Run = async () =>
            {
                entered.SetResult();
                await release.Task;
            }
        };
        InsulationResistanceSubStationRunner runner = new(InsulationResistanceDefinition.Instance, engine);
        Task<InsulationResistanceRunResult> first = runner.RunAsync(profile, profileStation(), instrument);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<InsulationResistanceRunResult> second = runner.RunAsync(profile, profileStation(), instrument);
        release.SetResult();

        InsulationResistanceRunResult[] results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.False(result.SafetyConfirmed));
        Assert.Equal(["Prepare", "Run", "Release"], engine.Calls);
    }

    private static InsulationResistanceRunResult EngineResult(InsulationResistanceProfileSection profile,
        InsulationResistanceOutcome outcome, bool safetyConfirmed = true)
    {
        InsulationResistanceChannelConfig channel = profile.Channels[0];
        return new("工位1", string.Empty, DateTimeOffset.Now, DateTimeOffset.Now,
            [new InsulationResistanceReading(1, "CH1", 1e-6, 1e-6, channel.LowerLimit, channel.UpperLimit,
                outcome == InsulationResistanceOutcome.Ok, Error: outcome == InsulationResistanceOutcome.Ok ? null : "stub")],
            outcome, SafetyConfirmed: safetyConfirmed);
    }

    private sealed class LifecycleEngine(IReadOnlyList<InsulationResistanceRunResult> results) : IInsulationResistanceEngine
    {
        private int _index;
        public List<string> Calls { get; } = [];
        public bool RequiresSafetyConfirmation { get; init; }
        public bool LatchesSafetyFault { get; init; }
        public bool RecoverySafe { get; set; } = true;
        public string? ReleaseError { get; init; }
        public Func<Task>? Run { get; init; }
        public Func<CancellationToken, Task>? Release { get; init; }
        public IReadOnlyList<SectionValidationError> ValidateProfile(InsulationResistanceProfileSection profile) => [];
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
            if (Release is not null) return Release(cancellationToken);
            return ReleaseError is null ? Task.CompletedTask : throw new InvalidOperationException(ReleaseError);
        }
        public async Task<InsulationResistanceRunResult> RunAsync(IInstrumentDevice instrument,
            InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("Run");
            if (Run is not null) await Run();
            return results[Math.Min(_index++, results.Count - 1)];
        }
        public Task<bool> IsSafetyRecoveredAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(RecoverySafe);
    }

    private static InsulationResistanceProfileSection InsulationProfile()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.SoakSeconds = 0;
        profile.SampleOffsetSeconds = 0;
        return profile;
    }

    private static InsulationResistanceSubStation profileStation() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };
}
