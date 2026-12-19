using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InternalResistance.Instrument;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Testing;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceRunnerTests
{
    private static InternalResistanceProfileSection ProfileWith(int count = 16)
    {
        InternalResistanceProfileSection profile = new() { ChannelCount = count, TriggerTimeoutMs = 5000, NgRetryCount = 0 };
        profile.Channels = InternalResistanceProfileSection.CreateDefaultChannels(count);
        foreach (InternalResistanceChannelConfig channel in profile.Channels.Take(count))
        {
            channel.Enabled = true;
            channel.RangeText = "[0,10]";
            channel.LowerLimit = 0;
            channel.UpperLimit = 10;
        }
        return profile;
    }

    private static InternalResistanceSubStation Station() =>
        new() { Name = "工位1" };

    [Fact]
    public async Task ApplyProfileAsync_WritesTriggerSourceComparatorScanModeAndChannelsOnce()
    {
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.ComparatorMode = "ATOL";
        profile.ForceScanMode = true;
        profile.Channels[1].Enabled = false;
        InstrumentCommandCoordinator coordinator = new();
        InternalResistanceSubStationRunner runner = new(coordinator, TimeSpan.Zero);
        FakeInstrument instrument = new();

        await runner.ApplyProfileAsync(profile, instrument, CancellationToken.None);

        Assert.Equal(
            [
                Th2518A30Commands.DisplayPageMeasure,
                Th2518A30Commands.ScanMode,
                Th2518A30Commands.ComparatorMode("ATOL"),
                Th2518A30Commands.ComparatorOff,
                Th2518A30Commands.TriggerSourceBus,
                "CHAN1:STAT ON",
                .. Enumerable.Range(2, 15).Select(id => $"CHAN{id}:STAT OFF")
            ],
            instrument.Sent);
        Assert.Empty(instrument.Queries);
    }

    [Fact]
    public async Task ApplyProfileAsync_ShrinkChannelCount_WritesOffForRemovedChannels()
    {
        InternalResistanceSubStationRunner runner = new(new InstrumentCommandCoordinator(), TimeSpan.Zero);
        FakeInstrument instrument = new();
        await runner.ApplyProfileAsync(ProfileWith(16), instrument, CancellationToken.None);
        instrument.Sent.Clear();

        await runner.ApplyProfileAsync(ProfileWith(8), instrument, CancellationToken.None);

        for (int id = 1; id <= 8; id++)
        {
            Assert.Contains($"CHAN{id}:STAT ON", instrument.Sent);
        }
        for (int id = 9; id <= 16; id++)
        {
            Assert.Contains($"CHAN{id}:STAT OFF", instrument.Sent);
        }
    }

    [Fact]
    public async Task ApplyProfileAsync_ComparatorEnabled_WritesFirstRangeLimitsForEnabledChannels()
    {
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.ComparatorEnabled = true;
        profile.ComparatorMode = "ABS";
        profile.Channels[0].RangeText = "[1,2];[3,4]";
        profile.Channels[1].Enabled = false;
        InternalResistanceSubStationRunner runner = new(new InstrumentCommandCoordinator(), TimeSpan.Zero);
        FakeInstrument instrument = new();

        await runner.ApplyProfileAsync(profile, instrument, CancellationToken.None);

        Assert.Contains(Th2518A30Commands.ComparatorOn, instrument.Sent);
        Assert.Contains(Th2518A30Commands.ChannelLimit(1, "ABS", false, 1), instrument.Sent);
        Assert.Contains(Th2518A30Commands.ChannelLimit(1, "ABS", true, 2), instrument.Sent);
        Assert.DoesNotContain(instrument.Sent, c => c.StartsWith("CHAN2:RES:", StringComparison.OrdinalIgnoreCase));
        Assert.True(instrument.Sent.IndexOf(Th2518A30Commands.ChannelLimit(1, "ABS", false, 1))
            > instrument.Sent.IndexOf("CHAN1:STAT ON"));
    }

    [Fact]
    public async Task RunAsync_ConvertsRawOhmsToDisplayUnit_BeforeCorrectionAndJudgment()
    {
        FakeInstrument instrument = new("+01,+1000.0,+02;+02,+2000.0,+01");
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.DisplayUnit = "kΩ";
        profile.Channels[0].RangeText = "[2,2.2]";
        profile.Channels[0].CorrectionK = 2;
        profile.Channels[0].CorrectionB = 0.1;
        profile.Channels[1].RangeText = "[1,3]";
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), profile, instrument, CancellationToken.None);

        Assert.True(outcome.Result.IsOk);
        Assert.Equal("kΩ", outcome.Result.DisplayUnit);
        Assert.Equal(2.1, outcome.Result.Channels[0].Value.GetValueOrDefault(), 9);
        Assert.Equal(1000.0, outcome.Result.Channels[0].RawValue);
        Assert.True(outcome.Result.Channels[0].IsOk);
        Assert.Equal(2.0, outcome.Result.Channels[1].Value.GetValueOrDefault(), 9);
        Assert.True(outcome.Result.Channels[1].IsOk);
    }

    [Fact]
    public async Task RunAsync_ParsesComparatorOnAndOffResponseFormats()
    {
        FakeInstrument withComparator = new("+01,+9.90000E+37,+02;+02,+2.5,+01");
        FakeInstrument withoutComparator = new("+01,+9.90000E+37;+02,+2.5");
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.Channels[0].RangeText = "[0,10]";
        profile.Channels[1].RangeText = "[0,10]";
        InternalResistanceSubStationRunner runner = new(new InstrumentCommandCoordinator(), TimeSpan.Zero);

        InternalResistanceSubStationRunOutcome on = await runner.RunAsync(Station(), profile, withComparator, CancellationToken.None);
        InternalResistanceSubStationRunOutcome off = await runner.RunAsync(Station(), profile, withoutComparator, CancellationToken.None);

        Assert.Equal(9.9e37, on.Result.Channels[0].Value.GetValueOrDefault(), 9);
        Assert.False(on.Result.Channels[0].IsOk);
        Assert.Equal(2.5, on.Result.Channels[1].Value.GetValueOrDefault(), 9);
        Assert.True(on.Result.Channels[1].IsOk);
        Assert.False(off.Result.Channels[0].IsOk);
        Assert.Equal(2.5, off.Result.Channels[1].Value.GetValueOrDefault(), 9);
        Assert.True(off.Result.Channels[1].IsOk);
    }

    [Fact]
    public async Task RunAsync_QueriesTriggerStarOnceAndReturnsAllChannels()
    {
        FakeInstrument instrument = new("CH01,1.5,+01;CH02,2.0,+01");
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), ProfileWith(2), instrument, CancellationToken.None);

        Assert.True(outcome.Result.IsOk);
        Assert.Null(outcome.Error);
        Assert.Equal(2, outcome.Result.Channels.Count);
        Assert.Equal(1, outcome.Result.Attempts);
        Assert.Empty(instrument.Sent);
        Assert.Equal([Th2518A30Commands.TriggerStar], instrument.Queries);
        Assert.Equal(1, instrument.QueryCount);
        Assert.All(outcome.Result.Channels, c => Assert.Equal("CH01,1.5,+01;CH02,2.0,+01", c.RawResponse));
    }

    [Fact]
    public async Task RunAsync_NgThenOk_RetriesTriggerStarUntilOk()
    {
        FakeInstrument instrument = new("CH01,20,+01", "CH01,1.5,+01");
        InternalResistanceProfileSection profile = ProfileWith(1);
        profile.NgRetryCount = 2;
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), profile, instrument, CancellationToken.None);

        Assert.True(outcome.Result.IsOk);
        Assert.Equal(2, outcome.Result.Attempts);
        Assert.Equal(2, instrument.QueryCount);
        Assert.Equal(2, instrument.Queries.Count(q => q == Th2518A30Commands.TriggerStar));
        Assert.Empty(instrument.Sent);
    }

    [Fact]
    public async Task RunAsync_NgExhaustsConfiguredRetryCount()
    {
        FakeInstrument instrument = new("CH01,20,+01");
        InternalResistanceProfileSection profile = ProfileWith(1);
        profile.NgRetryCount = 1;
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), profile, instrument, CancellationToken.None);

        Assert.False(outcome.Result.IsOk);
        Assert.Equal(2, outcome.Result.Attempts);
        Assert.Equal(2, instrument.QueryCount);
        Assert.Equal(2, instrument.Queries.Count(q => q == Th2518A30Commands.TriggerStar));
    }

    [Fact]
    public async Task RunAsync_MissingChannel_IsNgZeroWithActualAttempts()
    {
        FakeInstrument instrument = new("CH01,1.5,+01");
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), ProfileWith(4), instrument, CancellationToken.None);

        Assert.False(outcome.Result.IsOk);
        Assert.Equal(0, outcome.Result.Channels.Single(c => c.ChannelId == 2).Value);
        Assert.Equal(4, outcome.Result.Channels.Count);
        Assert.Equal(1, outcome.Result.Attempts);
        Assert.Equal(1, instrument.QueryCount);
    }

    [Theory]
    [InlineData("ATOL")]
    [InlineData("PTOL")]
    [InlineData("ABS")]
    public async Task RunAsync_RangeTextUsesInclusiveBoundsForEveryMode(string mode)
    {
        FakeInstrument lower = new("CH01,-20,+01;CH02,-22,+01");
        FakeInstrument upper = new("CH01,-23,+01;CH02,-23,+01");
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.ComparatorMode = mode;
        profile.Channels[0].RangeText = "[20,22]";
        profile.Channels[1].RangeText = "[20,22]";
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome ok = await runner.RunAsync(Station(), profile, lower, CancellationToken.None);
        InternalResistanceSubStationRunOutcome ng = await runner.RunAsync(Station(), profile, upper, CancellationToken.None);

        Assert.Equal(new[] { 20d, 22d }, ok.Result.Channels.Select(c => c.Value.GetValueOrDefault()));
        Assert.All(ok.Result.Channels, c => Assert.True(c.IsOk));
        Assert.Equal(new[] { 23d, 23d }, ng.Result.Channels.Select(c => c.Value.GetValueOrDefault()));
        Assert.All(ng.Result.Channels, c => Assert.False(c.IsOk));
    }

    [Fact]
    public async Task RunAsync_AppliesChannelCorrection_AndJudgesByRangeTextIgnoringInstrumentStatus()
    {
        FakeInstrument instrument = new("CH01,-2.0,+00;CH02,3.0,+01");
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.Channels[0].CorrectionK = 2;
        profile.Channels[0].CorrectionB = 1;
        profile.Channels[0].RangeText = "[5,5]";
        profile.Channels[1].CorrectionB = 5;
        profile.Channels[1].RangeText = "[8,8]";
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), profile, instrument, CancellationToken.None);

        Assert.True(outcome.Result.IsOk);
        Assert.Equal(new[] { 5d, 8d }, outcome.Result.Channels.Select(c => c.Value.GetValueOrDefault()));
        Assert.All(outcome.Result.Channels, c => Assert.True(c.IsOk));
        Assert.Equal(-2.0, outcome.Result.Channels[0].RawValue);
    }

    [Fact]
    public async Task RunAsync_TriggerFailureReturnsCompleteNgRows()
    {
        FakeInstrument instrument = new() { ThrowOnQuery = new InvalidOperationException("configure failed") };
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));
        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(Station(), ProfileWith(2), instrument, CancellationToken.None);

        Assert.Equal(1, outcome.Result.Attempts);
        Assert.Equal(new[] { 1, 2 }, outcome.Result.Channels.Select(c => c.ChannelId));
        Assert.All(outcome.Result.Channels, c => { Assert.Equal(0, c.Value); Assert.False(c.IsOk); });
        Assert.Equal(1, instrument.QueryCount);
        Assert.Empty(instrument.Sent);
    }

    [Fact]
    public async Task RunAsync_NoEnabledChannels_IsEmptyNgWithoutCommands()
    {
        FakeInstrument instrument = new();
        InternalResistanceProfileSection profile = ProfileWith(2);
        foreach (InternalResistanceChannelConfig channel in profile.Channels) channel.Enabled = false;
        InternalResistanceSubStationRunOutcome outcome = await new InternalResistanceSubStationRunner(new SemaphoreSlim(1, 1))
            .RunAsync(Station(), profile, instrument, CancellationToken.None);

        Assert.False(outcome.Result.IsOk);
        Assert.Empty(outcome.Result.Channels);
        Assert.Equal(0, outcome.Result.Attempts);
        Assert.Empty(instrument.Sent);
        Assert.Empty(instrument.Queries);
    }

    [Fact]
    public async Task RunAsync_InstrumentFailure_ReturnsNgOutcomeWithError()
    {
        FakeInstrument instrument = new() { ThrowOnQuery = new TimeoutException("仪器超时") };
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), ProfileWith(4), instrument, CancellationToken.None);

        Assert.False(outcome.Result.IsOk);
        Assert.Contains("仪器超时", outcome.Error);
        Assert.Equal(4, outcome.Result.Channels.Count);
        Assert.All(outcome.Result.Channels, c => Assert.False(c.IsOk));
        Assert.Equal(1, instrument.QueryCount);
        Assert.Equal(1, outcome.Result.Attempts);
    }

    [Fact]
    public async Task RunAsync_TriggerTimeout_ReturnsFailureWithAttempts()
    {
        FakeInstrument instrument = new() { ThrowOnQueryCommand = Th2518A30Commands.TriggerStar };
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), ProfileWith(1), instrument, CancellationToken.None);

        Assert.False(outcome.Result.IsOk);
        Assert.Contains("模拟触发超时", outcome.Error);
        Assert.Equal(1, outcome.Result.Attempts);
        Assert.Equal(1, instrument.QueryCount);
        Assert.Equal(1, outcome.Result.Channels.Count);
        Assert.False(outcome.Result.Channels[0].IsOk);
    }

    [Fact]
    public async Task Adapter_TimeoutCancelsDeviceAndAwaitsTransportCleanup()
    {
        DelayedInstrument device = new();
        InstrumentCommandAdapter adapter = new(device);

        await Assert.ThrowsAsync<TimeoutException>(() => adapter.QueryAsync("TRIG", TimeSpan.FromMilliseconds(30)));

        Assert.True(device.CancellationObserved.Task.IsCompletedSuccessfully);
        Assert.True(device.CleanupFinished.Task.IsCompletedSuccessfully);
        device.Block = false;
        Assert.Equal("OK", await adapter.QueryAsync("TRIG", TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Coordinator_ReleasesGateAndHeartbeatOnlyAfterOperationCleanup()
    {
        InstrumentCommandCoordinator coordinator = new();
        DelayedInstrument device = new();
        TaskCompletionSource operationEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> first = coordinator.ExecuteAsync(device, async token =>
        {
            operationEntered.TrySetResult();
            await release.Task.WaitAsync(token);
            device.Block = false;
            Assert.Equal("OK", await device.QueryAsync("TRIG", token));
            return true;
        });
        Task<bool> second = coordinator.ExecuteAsync(device, async token =>
        {
            Assert.Equal("OK", await device.QueryAsync("TRIG", token));
            return true;
        });
        await operationEntered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1, device.HeartbeatSuppressions);
        Assert.False(second.IsCompleted);
        release.SetResult();
        Assert.True(await first);
        Assert.True(device.CleanupFinished.Task.IsCompletedSuccessfully);
        Assert.True(await second);
        Assert.Equal(0, device.HeartbeatSuppressions);
    }

    private sealed class DelayedInstrument : HardwareDeviceBase, IInstrumentDevice, IInstrumentHeartbeatControl
    {
        private int _heartbeatSuppressions;
        public DelayedInstrument() : base("TH2518A30-1", "TH2518A30", "TEST", HardwareCategory.Instrument) { }
        public bool Block { get; set; } = true;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CleanupFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int HeartbeatSuppressions => Volatile.Read(ref _heartbeatSuppressions);

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try
            {
                if (Block) await Task.Delay(Timeout.Infinite, cancellationToken);
                return "OK";
            }
            catch (OperationCanceledException)
            {
                CancellationObserved.TrySetResult();
                throw;
            }
            finally
            {
                CleanupFinished.TrySetResult();
            }
        }

        public Task SendAsync(string command, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived { add { } remove { } }
        public IDisposable SuppressHeartbeat()
        {
            Interlocked.Increment(ref _heartbeatSuppressions);
            return new Lease(this);
        }

        private sealed class Lease : IDisposable
        {
            private readonly DelayedInstrument _owner;
            private bool _disposed;
            public Lease(DelayedInstrument owner) => _owner = owner;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Interlocked.Decrement(ref _owner._heartbeatSuppressions);
            }
        }
    }

    private sealed class FakeInstrument : IInstrumentCommandChannel
    {
        private readonly string[] _triggerResponses;
        private int _triggerIndex;

        public FakeInstrument(params string[] triggerResponses)
        {
            _triggerResponses = triggerResponses;
        }

        public List<string> Sent { get; } = [];
        public List<string> Queries { get; } = [];
        public int QueryCount { get; private set; }
        public Exception? ThrowOnQuery { get; init; }
        public Exception? ThrowOnSend { get; init; }
        public string? ThrowOnQueryCommand { get; init; }

        public Task<string> QueryAsync(string command, TimeSpan timeout, CancellationToken ct)
        {
            QueryCount++;
            Queries.Add(command);
            if (ThrowOnQuery is not null) throw ThrowOnQuery;
            if (ThrowOnQueryCommand is not null
                && string.Equals(command, ThrowOnQueryCommand, StringComparison.OrdinalIgnoreCase))
            {
                throw new TimeoutException($"模拟触发超时：{command}");
            }
            if (string.Equals(command, Th2518A30Commands.TriggerStar, StringComparison.OrdinalIgnoreCase))
            {
                if (_triggerResponses.Length == 0) return Task.FromResult(string.Empty);
                if (_triggerResponses.Length == 1) return Task.FromResult(_triggerResponses[0]);
                return Task.FromResult(_triggerResponses[Math.Min(_triggerIndex++, _triggerResponses.Length - 1)]);
            }
            return Task.FromResult(string.Empty);
        }

        public Task SendAsync(string command, CancellationToken ct)
        {
            if (ThrowOnSend is not null)
            {
                throw ThrowOnSend;
            }

            Sent.Add(command);
            return Task.CompletedTask;
        }
    }
}
