using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.UI;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.Testing;

namespace AppFramework.Module.ResistanceTest.Tests;

public sealed class ResistanceTestSubStationRunnerTests
{
    [Fact]
    public async Task Runner_PreparesBeforeRun_AndReleasesAfterCompletion()
    {
        List<string> events = [];
        FakeEngine engine = new(events);
        ResistanceTestProfileSection profile = ValidProfile();
        ResistanceTestSubStation subStation = Station();

        ResistanceTestRunResult result = await RunAsync(engine, profile, subStation);

        Assert.Equal(ResistanceTestOutcome.Ok, result.Outcome);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseFailure_ForcesInvalidInsteadOfOk()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { ReleaseException = new InvalidOperationException("放电失败") };
        ResistanceTestProfileSection profile = ValidProfile();

        ResistanceTestRunResult result = await RunAsync(engine, profile, Station());

        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.IsOk);
        Assert.Contains("安全释放失败", result.Error);
        Assert.Equal(["prepare", "run", "release"], events);
    }

    [Fact]
    public async Task Runner_ReleaseRunsEvenWhenEngineIsCancelled()
    {
        List<string> events = [];
        FakeEngine engine = new(events) { RunException = new OperationCanceledException() };
        ResistanceTestProfileSection profile = ValidProfile();

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(engine, profile, Station()));

        Assert.Equal(["prepare", "run", "release"], events);
    }

    private static Task<ResistanceTestRunResult> RunAsync(
        IResistanceTestEngine engine, ResistanceTestProfileSection profile, ResistanceTestSubStation subStation)
    {
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("");
        ResistanceTestSubStationRunner runner = new(CapacitanceDefinition.Instance, engine, new InstrumentCommandCoordinator());
        return runner.RunAsync(profile, subStation, instrument);
    }

    private static ResistanceTestProfileSection ValidProfile()
    {
        ResistanceTestProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.SetupCommands = ["FREQ 1000"];
        profile.QueryCommand = "FETC?";
        return profile;
    }

    private static ResistanceTestSubStation Station() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };

    private sealed class FakeEngine(List<string> events) : IResistanceTestEngine
    {
        public Exception? ReleaseException { get; init; }
        public Exception? RunException { get; init; }

        public IReadOnlyList<SectionValidationError> ValidateProfile(ResistanceTestProfileSection profile) => [];

        public Task PrepareAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
            ResistanceTestSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("prepare");
            return Task.CompletedTask;
        }

        public Task ReleaseAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
            ResistanceTestSubStation subStation, CancellationToken cancellationToken = default)
        {
            events.Add("release");
            return ReleaseException is null ? Task.CompletedTask : Task.FromException(ReleaseException);
        }

        public Task<ResistanceTestRunResult> RunAsync(IInstrumentDevice instrument,
            ResistanceTestProfileSection profile, ResistanceTestSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            events.Add("run");
            if (RunException is not null) return Task.FromException<ResistanceTestRunResult>(RunException);
            DateTimeOffset now = DateTimeOffset.Now;
            return Task.FromResult(new ResistanceTestRunResult(
                subStation.Name, string.Empty, now, now, [], ResistanceTestOutcome.Ok, 0));
        }
    }
}
