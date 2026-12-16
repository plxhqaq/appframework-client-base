using AppFramework.Hardware.Instrument;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceSubStationRunnerTests
{
    [Fact]
    public async Task Runner_PreparesBeforeRun_AndReleasesAfterCompletion()
    {
        List<string> events = [];
        FakeEngine engine = new(events);
        InsulationResistanceProfileSection profile = ValidProfile();
        InsulationResistanceSubStation subStation = Station();

        InsulationResistanceRunResult result = await RunAsync(engine, profile, subStation);

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseFailure_ForcesInvalidInsteadOfOk()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { ReleaseException = new InvalidOperationException("放电失败") };
        InsulationResistanceProfileSection profile = ValidProfile();

        InsulationResistanceRunResult result = await RunAsync(engine, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.IsOk);
        Assert.Contains("安全释放失败", result.Error);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseRunsEvenWhenEngineIsCancelled()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { RunException = new OperationCanceledException() };
        InsulationResistanceProfileSection profile = ValidProfile();

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(engine, profile, Station()));

        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_RetriesNgUntilOk_AndReleasesEachAttempt()
    {
        List<string> events = [];
        FakeEngine engine = new(events)
        {
            Outcomes = [InsulationResistanceOutcome.Ng, InsulationResistanceOutcome.Ok]
        };
        InsulationResistanceProfileSection profile = ValidProfile();
        profile.NgRetryCount = 2;

        InsulationResistanceRunResult result = await RunAsync(engine, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["prepare", "run", "release", "prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_StopsNgRetryAfterConfiguredCountExhausted()
    {
        List<string> events = [];
        FakeEngine engine = new(events)
        {
            Outcomes = [InsulationResistanceOutcome.Ng, InsulationResistanceOutcome.Ng, InsulationResistanceOutcome.Ok]
        };
        InsulationResistanceProfileSection profile = ValidProfile();
        profile.NgRetryCount = 1;

        InsulationResistanceRunResult result = await RunAsync(engine, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ng, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["prepare", "run", "release", "prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_DoesNotRetryInvalidOutcomeOrWhenRetryCountIsZero()
    {
        List<string> invalidEvents = [];
        FakeEngine invalidEngine = new(invalidEvents)
        {
            Outcomes = [InsulationResistanceOutcome.Invalid, InsulationResistanceOutcome.Ok]
        };
        InsulationResistanceProfileSection invalidProfile = ValidProfile();
        invalidProfile.NgRetryCount = 2;
        InsulationResistanceRunResult invalid = await RunAsync(invalidEngine, invalidProfile, Station());

        List<string> zeroEvents = [];
        FakeEngine zeroEngine = new(zeroEvents)
        {
            Outcomes = [InsulationResistanceOutcome.Ng, InsulationResistanceOutcome.Ok]
        };
        InsulationResistanceProfileSection zeroProfile = ValidProfile();
        zeroProfile.NgRetryCount = 0;
        InsulationResistanceRunResult zero = await RunAsync(zeroEngine, zeroProfile, Station());

        Assert.Equal(InsulationResistanceOutcome.Invalid, invalid.Outcome);
        Assert.Equal(1, invalid.Attempts);
        Assert.Equal(["prepare", "run", "release"], invalidEvents);
        Assert.Equal(InsulationResistanceOutcome.Ng, zero.Outcome);
        Assert.Equal(1, zero.Attempts);
        Assert.Equal(["prepare", "run", "release"], zeroEvents);
    }

    private static Task<InsulationResistanceRunResult> RunAsync(
        IInsulationResistanceEngine engine, InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation)
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("");
        InsulationResistanceSubStationRunner runner = new(InsulationResistanceDefinition.Instance, engine, new InstrumentCommandCoordinator());
        return runner.RunAsync(profile, subStation, instrument);
    }

    private static InsulationResistanceProfileSection ValidProfile()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        return profile;
    }

    private static InsulationResistanceSubStation Station() => new()
    {
        Name = "工位1",
        Enabled = true
    };

    private sealed class FakeEngine(List<string> events) : IInsulationResistanceEngine
    {
        private int _runCount;
        public Exception? ReleaseException { get; init; }
        public Exception? RunException { get; init; }
        public IReadOnlyList<InsulationResistanceOutcome> Outcomes { get; init; } = [InsulationResistanceOutcome.Ok];

        public IReadOnlyList<SectionValidationError> ValidateProfile(InsulationResistanceProfileSection profile) => [];

        public Task PrepareAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
            InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("prepare");
            return Task.CompletedTask;
        }

        public Task ReleaseAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
            InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("release");
            return ReleaseException is null ? Task.CompletedTask : Task.FromException(ReleaseException);
        }

        public Task<InsulationResistanceRunResult> RunAsync(IInstrumentDevice instrument,
            InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            events.Add("run");
            if (RunException is not null) return Task.FromException<InsulationResistanceRunResult>(RunException);
            DateTimeOffset now = DateTimeOffset.Now;
            InsulationResistanceOutcome outcome = Outcomes[Math.Min(_runCount++, Outcomes.Count - 1)];
            return Task.FromResult(new InsulationResistanceRunResult(
                subStation.Name, string.Empty, now, now, [], outcome, 0));
        }
    }
}
