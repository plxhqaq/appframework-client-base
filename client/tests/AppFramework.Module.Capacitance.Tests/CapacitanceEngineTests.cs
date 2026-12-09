using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.UI;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Testing;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class CapacitanceEngineTests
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
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("1nF");
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        if (queryMissing) profile.QueryCommand = "  ";
        else profile.SetupCommands = [" "];

        LcrSerialEngine engine = new();
        CapacitanceRunResult result = await engine.RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
        Assert.Contains(engine.ValidateProfile(profile), error => error.Member == expectedMember);
    }

    [Fact]
    public async Task LcrEngine_UsesConfiguredCommands_AndStoresFarads()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("C=1.25e-6F");
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.SetupCommands = ["FREQ 1000", "FUNC:IMP CP"];
        profile.QueryCommand = "FETC?";

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal(["FREQ 1000", "FUNC:IMP CP", "CHAN1", "*TRG"], instrument.SentCommands);
        Assert.Equal(1, instrument.QueryCount);
        Assert.Equal(1.25e-6, Assert.Single(result.Readings).RawValue);
        Assert.Equal(1.25e-6, result.Readings[0].Value);
    }

    [Fact]
    public void ResultComposer_UnconfirmedSafetyCannotProduceSuccessfulItem()
    {
        CapacitanceProfileSection profile = CapacitanceProfile();
        CapacitanceRunResult result = EngineResult(profile, CapacitanceOutcome.Ok, safetyConfirmed: false);

        GraphExecutionResult graph = CapacitanceResultComposer.Compose(result, CapacitanceDefinition.Instance);

        Assert.False(graph.OverallOk);
        Assert.False(Assert.Single(graph.ItemResults).IsSuccess);
    }

    [Fact]
    public async Task Runner_PreparesRunsAndReleasesForEveryNgAttempt()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("1nF");
        CapacitanceProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ng), EngineResult(profile, CapacitanceOutcome.Ok)]);
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult result = await runner.RunAsync(instrument: instrument, profile: profile,
            subStation: profileStation(), ngRetryCount: 1);

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["Prepare", "Run", "Release", "Prepare", "Run", "Release"], engine.Calls);
    }

    [Fact]
    public async Task Runner_UnconfirmedSafetyStopsRetriesLatchesFaultAndRequiresRecovery()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("1nF");
        CapacitanceProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ng, safetyConfirmed: false)])
        {
            RequiresSafetyConfirmation = true,
            LatchesSafetyFault = true,
            RecoverySafe = false
        };
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult first = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);
        CapacitanceRunResult second = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);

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
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("1nF");
        CapacitanceProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败"
        };
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Equal(1, result.Attempts);
        Assert.Single(result.Readings);
        Assert.Contains("模拟放电失败", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ReleaseTimeoutLatchesFaultWithoutWaitingForEngine()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("1nF");
        CapacitanceProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            Release = _ => new TaskCompletionSource().Task
        };
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("释放超时", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ConcurrentCallerRechecksLatchedFaultInsideCommandGate()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("1nF");
        CapacitanceProfileSection profile = CapacitanceProfile();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败",
            Run = async () =>
            {
                entered.SetResult();
                await release.Task;
            }
        };
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);
        Task<CapacitanceRunResult> first = runner.RunAsync(profile, profileStation(), instrument);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<CapacitanceRunResult> second = runner.RunAsync(profile, profileStation(), instrument);
        release.SetResult();

        CapacitanceRunResult[] results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.False(result.SafetyConfirmed));
        Assert.Equal(["Prepare", "Run", "Release"], engine.Calls);
    }

    private static CapacitanceRunResult EngineResult(CapacitanceProfileSection profile,
        CapacitanceOutcome outcome, bool safetyConfirmed = true)
    {
        CapacitanceChannelConfig channel = profile.Channels[0];
        return new("工位1", string.Empty, DateTimeOffset.Now, DateTimeOffset.Now,
            [new CapacitanceReading(1, "CH1", 1e-6, 1e-6, channel.LowerLimit, channel.UpperLimit,
                outcome == CapacitanceOutcome.Ok, Error: outcome == CapacitanceOutcome.Ok ? null : "stub")],
            outcome, SafetyConfirmed: safetyConfirmed);
    }

    private sealed class LifecycleEngine(IReadOnlyList<CapacitanceRunResult> results) : ICapacitanceEngine
    {
        private int _index;
        public List<string> Calls { get; } = [];
        public bool RequiresSafetyConfirmation { get; init; }
        public bool LatchesSafetyFault { get; init; }
        public bool RecoverySafe { get; set; } = true;
        public string? ReleaseError { get; init; }
        public Func<Task>? Run { get; init; }
        public Func<CancellationToken, Task>? Release { get; init; }
        public IReadOnlyList<SectionValidationError> ValidateProfile(CapacitanceProfileSection profile) => [];
        public Task PrepareAsync(IInstrumentDevice instrument, CapacitanceProfileSection profile,
            CapacitanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Prepare");
            return Task.CompletedTask;
        }
        public Task ReleaseAsync(IInstrumentDevice instrument, CapacitanceProfileSection profile,
            CapacitanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Release");
            if (Release is not null) return Release(cancellationToken);
            return ReleaseError is null ? Task.CompletedTask : throw new InvalidOperationException(ReleaseError);
        }
        public async Task<CapacitanceRunResult> RunAsync(IInstrumentDevice instrument,
            CapacitanceProfileSection profile, CapacitanceSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("Run");
            if (Run is not null) await Run();
            return results[Math.Min(_index++, results.Count - 1)];
        }
        public Task<bool> IsSafetyRecoveredAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(RecoverySafe);
    }

    private static CapacitanceProfileSection CapacitanceProfile()
    {
        CapacitanceProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.SetupCommands = ["FREQ?"];
        profile.QueryCommand = "FETC?";
        return profile;
    }

    private static CapacitanceSubStation profileStation() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };
}
