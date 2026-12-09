using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.EcgResistance.UI;
using AppFramework.Module.EcgResistance.Models;
using AppFramework.Module.EcgResistance.Testing;

namespace AppFramework.Module.EcgResistance.Tests;

public sealed class EcgResistanceEngineTests
{
    [Fact]
    public async Task EcgEngine_ConfiguresScanLimitsAndChannelStates()
    {
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("CH1,100,+01;CH2,100,-01", "TH2518A30");
        await instrument.ConnectAsync();
        EcgResistanceProfileSection profile = EcgResistanceDefinition.Instance.CreateProfile();
        profile.Channels[0].UpperLimit = 200;
        profile.Channels[0].LowerLimit = 50;
        profile.Channels[1].Enabled = true;
        EcgResistanceSubStation station = new()
        {
            Name = "工位1",
            AddressStart = 300,
            FirstChannel = 1,
            ChannelCount = 2,
            Enabled = true
        };

        EcgResistanceRunResult result = await new EcgResistanceEngine().RunAsync(
            instrument, profile, station, CancellationToken.None);

        Assert.Equal(EcgResistanceOutcome.Ng, result.Outcome);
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
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("CH1,100,+01", "TH2518A30");
        await instrument.ConnectAsync();
        EcgResistanceProfileSection profile = EcgResistanceDefinition.Instance.CreateProfile();
        EcgResistanceSubStation station = new()
        {
            Name = "工位1",
            AddressStart = 300,
            FirstChannel = 1,
            ChannelCount = 1,
            Enabled = true
        };

        EcgResistanceRunResult result = await new EcgResistanceEngine().RunAsync(
            instrument, profile, station, CancellationToken.None);

        Assert.Equal(EcgResistanceOutcome.Ok, result.Outcome);
        Assert.Contains(Th2518A30Commands.ChannelState(1, true), instrument.SentCommands);
        for (int channel = 2; channel <= 16; channel++)
            Assert.True(instrument.SentCommands.Contains(Th2518A30Commands.ChannelState(channel, false)),
                string.Join('\n', instrument.SentCommands));
    }

    [Fact]
    public void ResultComposer_UnconfirmedSafetyCannotProduceSuccessfulItem()
    {
        EcgResistanceProfileSection profile = EcgProfile();
        EcgResistanceRunResult result = EngineResult(profile, EcgResistanceOutcome.Ok, safetyConfirmed: false);

        GraphExecutionResult graph = EcgResistanceResultComposer.Compose(result, EcgResistanceDefinition.Instance);

        Assert.False(graph.OverallOk);
        Assert.False(Assert.Single(graph.ItemResults).IsSuccess);
    }

    [Fact]
    public async Task Runner_PreparesRunsAndReleasesForEveryNgAttempt()
    {
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("1nF");
        EcgResistanceProfileSection profile = EcgProfile();
        LifecycleEngine engine = new([EngineResult(profile, EcgResistanceOutcome.Ng), EngineResult(profile, EcgResistanceOutcome.Ok)]);
        EcgResistanceSubStationRunner runner = new(EcgResistanceDefinition.Instance, engine);

        EcgResistanceRunResult result = await runner.RunAsync(instrument: instrument, profile: profile,
            subStation: profileStation(), ngRetryCount: 1);

        Assert.Equal(EcgResistanceOutcome.Ok, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["Prepare", "Run", "Release", "Prepare", "Run", "Release"], engine.Calls);
    }

    [Fact]
    public async Task Runner_UnconfirmedSafetyStopsRetriesLatchesFaultAndRequiresRecovery()
    {
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("1nF");
        EcgResistanceProfileSection profile = EcgProfile();
        LifecycleEngine engine = new([EngineResult(profile, EcgResistanceOutcome.Ng, safetyConfirmed: false)])
        {
            RequiresSafetyConfirmation = true,
            LatchesSafetyFault = true,
            RecoverySafe = false
        };
        EcgResistanceSubStationRunner runner = new(EcgResistanceDefinition.Instance, engine);

        EcgResistanceRunResult first = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);
        EcgResistanceRunResult second = await runner.RunAsync(profile, profileStation(), instrument, ngRetryCount: 3);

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
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("1nF");
        EcgResistanceProfileSection profile = EcgProfile();
        LifecycleEngine engine = new([EngineResult(profile, EcgResistanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败"
        };
        EcgResistanceSubStationRunner runner = new(EcgResistanceDefinition.Instance, engine);

        EcgResistanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument);

        Assert.Equal(EcgResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Equal(1, result.Attempts);
        Assert.Single(result.Readings);
        Assert.Contains("模拟放电失败", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ReleaseTimeoutLatchesFaultWithoutWaitingForEngine()
    {
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("1nF");
        EcgResistanceProfileSection profile = EcgProfile();
        LifecycleEngine engine = new([EngineResult(profile, EcgResistanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            Release = _ => new TaskCompletionSource().Task
        };
        EcgResistanceSubStationRunner runner = new(EcgResistanceDefinition.Instance, engine);

        EcgResistanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(EcgResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("释放超时", result.Error);
        Assert.True(runner.IsSafetyFaulted);
    }

    [Fact]
    public async Task Runner_ConcurrentCallerRechecksLatchedFaultInsideCommandGate()
    {
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("1nF");
        EcgResistanceProfileSection profile = EcgProfile();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LifecycleEngine engine = new([EngineResult(profile, EcgResistanceOutcome.Ok)])
        {
            RequiresSafetyConfirmation = true,
            ReleaseError = "模拟放电失败",
            Run = async () =>
            {
                entered.SetResult();
                await release.Task;
            }
        };
        EcgResistanceSubStationRunner runner = new(EcgResistanceDefinition.Instance, engine);
        Task<EcgResistanceRunResult> first = runner.RunAsync(profile, profileStation(), instrument);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<EcgResistanceRunResult> second = runner.RunAsync(profile, profileStation(), instrument);
        release.SetResult();

        EcgResistanceRunResult[] results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.False(result.SafetyConfirmed));
        Assert.Equal(["Prepare", "Run", "Release"], engine.Calls);
    }

    private static EcgResistanceRunResult EngineResult(EcgResistanceProfileSection profile,
        EcgResistanceOutcome outcome, bool safetyConfirmed = true)
    {
        EcgResistanceChannelConfig channel = profile.Channels[0];
        return new("工位1", string.Empty, DateTimeOffset.Now, DateTimeOffset.Now,
            [new EcgResistanceReading(1, "CH1", 1e-6, 1e-6, channel.LowerLimit, channel.UpperLimit,
                outcome == EcgResistanceOutcome.Ok, Error: outcome == EcgResistanceOutcome.Ok ? null : "stub")],
            outcome, SafetyConfirmed: safetyConfirmed);
    }

    private sealed class LifecycleEngine(IReadOnlyList<EcgResistanceRunResult> results) : IEcgResistanceEngine
    {
        private int _index;
        public List<string> Calls { get; } = [];
        public bool RequiresSafetyConfirmation { get; init; }
        public bool LatchesSafetyFault { get; init; }
        public bool RecoverySafe { get; set; } = true;
        public string? ReleaseError { get; init; }
        public Func<Task>? Run { get; init; }
        public Func<CancellationToken, Task>? Release { get; init; }
        public IReadOnlyList<SectionValidationError> ValidateProfile(EcgResistanceProfileSection profile) => [];
        public Task PrepareAsync(IInstrumentDevice instrument, EcgResistanceProfileSection profile,
            EcgResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Prepare");
            return Task.CompletedTask;
        }
        public Task ReleaseAsync(IInstrumentDevice instrument, EcgResistanceProfileSection profile,
            EcgResistanceSubStation subStation, CancellationToken cancellationToken = default)
        {
            Calls.Add("Release");
            if (Release is not null) return Release(cancellationToken);
            return ReleaseError is null ? Task.CompletedTask : throw new InvalidOperationException(ReleaseError);
        }
        public async Task<EcgResistanceRunResult> RunAsync(IInstrumentDevice instrument,
            EcgResistanceProfileSection profile, EcgResistanceSubStation subStation,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("Run");
            if (Run is not null) await Run();
            return results[Math.Min(_index++, results.Count - 1)];
        }
        public Task<bool> IsSafetyRecoveredAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(RecoverySafe);
    }

    private static EcgResistanceProfileSection EcgProfile()
    {
        EcgResistanceProfileSection profile = EcgResistanceDefinition.Instance.CreateProfile();
        return profile;
    }

    private static EcgResistanceSubStation profileStation() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };
}
