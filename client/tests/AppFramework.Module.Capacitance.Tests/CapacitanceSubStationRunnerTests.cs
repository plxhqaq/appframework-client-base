using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.UI;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Testing;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class CapacitanceSubStationRunnerTests
{
    [Fact]
    public async Task Runner_PreparesBeforeRun_AndReleasesAfterCompletion()
    {
        List<string> events = [];
        FakeEngine engine = new(events);
        CapacitanceProfileSection profile = ValidProfile();
        CapacitanceSubStation subStation = Station();

        CapacitanceRunResult result = await RunAsync(engine, profile, subStation);

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseFailure_ForcesInvalidInsteadOfOk()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { ReleaseException = new InvalidOperationException("放电失败") };
        CapacitanceProfileSection profile = ValidProfile();

        CapacitanceRunResult result = await RunAsync(engine, profile, Station());

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.False(result.IsOk);
        Assert.Contains("安全释放失败", result.Error);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseRunsEvenWhenEngineIsCancelled()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { RunException = new OperationCanceledException() };
        CapacitanceProfileSection profile = ValidProfile();

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(engine, profile, Station()));

        Assert.Equal(["prepare", "run", "release"], events);
    }

    private static Task<CapacitanceRunResult> RunAsync(
        ICapacitanceEngine engine, CapacitanceProfileSection profile, CapacitanceSubStation subStation)
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("");
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine, new InstrumentCommandCoordinator());
        return runner.RunAsync(profile, subStation, instrument);
    }

    private static CapacitanceProfileSection ValidProfile()
    {
        CapacitanceProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.SetupCommands = ["FREQ 1000"];
        profile.QueryCommand = "FETC?";
        return profile;
    }

    private static CapacitanceSubStation Station() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };

    private sealed class FakeEngine(List<string> events) : ICapacitanceEngine
    {
        public Exception? ReleaseException { get; init; }
        public Exception? RunException { get; init; }

        public IReadOnlyList<SectionValidationError> ValidateProfile(CapacitanceProfileSection profile) => [];

        public Task PrepareAsync(IInstrumentDevice instrument, CapacitanceProfileSection profile,
            CapacitanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("prepare");
            return Task.CompletedTask;
        }

        public Task ReleaseAsync(IInstrumentDevice instrument, CapacitanceProfileSection profile,
            CapacitanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("release");
            return ReleaseException is null ? Task.CompletedTask : Task.FromException(ReleaseException);
        }

        public Task<CapacitanceRunResult> RunAsync(IInstrumentDevice instrument,
            CapacitanceProfileSection profile, CapacitanceSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            events.Add("run");
            if (RunException is not null) return Task.FromException<CapacitanceRunResult>(RunException);
            DateTimeOffset now = DateTimeOffset.Now;
            return Task.FromResult(new CapacitanceRunResult(
                subStation.Name, string.Empty, now, now, [], CapacitanceOutcome.Ok, 0));
        }
    }
}
