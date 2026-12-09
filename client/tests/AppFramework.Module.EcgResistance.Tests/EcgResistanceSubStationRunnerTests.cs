using AppFramework.Hardware.Instrument;
using AppFramework.Module.EcgResistance.Models;
using AppFramework.Module.EcgResistance.Testing;

namespace AppFramework.Module.EcgResistance.Tests;

public sealed class EcgResistanceSubStationRunnerTests
{
    [Fact]
    public async Task Runner_PreparesBeforeRun_AndReleasesAfterCompletion()
    {
        List<string> events = [];
        FakeEngine engine = new(events);
        EcgResistanceProfileSection profile = ValidProfile();
        EcgResistanceSubStation subStation = Station();

        EcgResistanceRunResult result = await RunAsync(engine, profile, subStation);

        Assert.Equal(EcgResistanceOutcome.Ok, result.Outcome);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseFailure_ForcesInvalidInsteadOfOk()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { ReleaseException = new InvalidOperationException("放电失败") };
        EcgResistanceProfileSection profile = ValidProfile();

        EcgResistanceRunResult result = await RunAsync(engine, profile, Station());

        Assert.Equal(EcgResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.IsOk);
        Assert.Contains("安全释放失败", result.Error);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseRunsEvenWhenEngineIsCancelled()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { RunException = new OperationCanceledException() };
        EcgResistanceProfileSection profile = ValidProfile();

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(engine, profile, Station()));

        Assert.Equal(["prepare", "run", "release"], events);
    }

    private static Task<EcgResistanceRunResult> RunAsync(
        IEcgResistanceEngine engine, EcgResistanceProfileSection profile, EcgResistanceSubStation subStation)
    {
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("");
        EcgResistanceSubStationRunner runner = new(EcgResistanceDefinition.Instance, engine, new InstrumentCommandCoordinator());
        return runner.RunAsync(profile, subStation, instrument);
    }

    private static EcgResistanceProfileSection ValidProfile()
    {
        EcgResistanceProfileSection profile = EcgResistanceDefinition.Instance.CreateProfile();
        return profile;
    }

    private static EcgResistanceSubStation Station() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };

    private sealed class FakeEngine(List<string> events) : IEcgResistanceEngine
    {
        public Exception? ReleaseException { get; init; }
        public Exception? RunException { get; init; }

        public IReadOnlyList<SectionValidationError> ValidateProfile(EcgResistanceProfileSection profile) => [];

        public Task PrepareAsync(IInstrumentDevice instrument, EcgResistanceProfileSection profile,
            EcgResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("prepare");
            return Task.CompletedTask;
        }

        public Task ReleaseAsync(IInstrumentDevice instrument, EcgResistanceProfileSection profile,
            EcgResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("release");
            return ReleaseException is null ? Task.CompletedTask : Task.FromException(ReleaseException);
        }

        public Task<EcgResistanceRunResult> RunAsync(IInstrumentDevice instrument,
            EcgResistanceProfileSection profile, EcgResistanceSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            events.Add("run");
            if (RunException is not null) return Task.FromException<EcgResistanceRunResult>(RunException);
            DateTimeOffset now = DateTimeOffset.Now;
            return Task.FromResult(new EcgResistanceRunResult(
                subStation.Name, string.Empty, now, now, [], EcgResistanceOutcome.Ok, 0));
        }
    }
}
