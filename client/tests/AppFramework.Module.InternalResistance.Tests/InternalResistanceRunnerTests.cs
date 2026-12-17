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
            channel.LowerLimit = 0;
            channel.UpperLimit = 10;
        }
        return profile;
    }

    private static InternalResistanceSubStation Station() =>
        new() { Name = "工位1" };

    [Fact]
    public async Task RunAsync_OldPlcFlow_QueriesChannelStates_SendsOnOnlyWhenNeeded_TriggersFourTimes()
    {
        FakeInstrument instrument = new("CH01,1.5,+01;CH02,2.0,+01");
        instrument.ChannelStates[1] = "0";
        instrument.ChannelStates[2] = "1";
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), ProfileWith(2), instrument, CancellationToken.None);

        Assert.True(outcome.Result.IsOk);
        Assert.Null(outcome.Error);
        Assert.Equal(2, outcome.Result.Channels.Count);
        Assert.Equal(1, outcome.Result.Attempts);
        Assert.Equal(["DISP:PAGE MEAS", "CHAN1:STAT ON"], instrument.Sent);
        Assert.Equal(["CHAN1:STAT?", "CHAN2:STAT?", "TRIG", "TRIG", "TRIG", "TRIG"], instrument.Queries);
        Assert.Equal(6, instrument.QueryCount);
        Assert.All(outcome.Result.Channels, c => Assert.Equal("CH01,1.5,+01;CH02,2.0,+01", c.RawResponse));
        Assert.DoesNotContain(instrument.Sent, command => command.Contains("COMP:", StringComparison.Ordinal));
        Assert.DoesNotContain(instrument.Sent, command => command.Contains(":RES:", StringComparison.Ordinal));
        Assert.DoesNotContain(instrument.Sent, command => command.Contains(":STAT OFF", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_NgThenOk_RetriesOldFlowUntilOk()
    {
        FakeInstrument instrument = new(
            "", "", "", "CH01,20,+01",
            "", "", "", "CH01,1.5,+01");
        InternalResistanceProfileSection profile = ProfileWith(1);
        profile.NgRetryCount = 2;
        instrument.ChannelStates[1] = "0";
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), profile, instrument, CancellationToken.None);

        Assert.True(outcome.Result.IsOk);
        Assert.Equal(2, outcome.Result.Attempts);
        Assert.Equal(10, instrument.QueryCount);
        Assert.Equal(8, instrument.Queries.Count(q => q == Th2518A30Commands.Trigger));
        Assert.Equal(2, instrument.Queries.Count(q => q == "CHAN1:STAT?"));
        Assert.Equal(
            ["DISP:PAGE MEAS", "CHAN1:STAT ON", "DISP:PAGE MEAS", "CHAN1:STAT ON"],
            instrument.Sent);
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
        Assert.Equal(10, instrument.QueryCount);
        Assert.Equal(8, instrument.Queries.Count(q => q == Th2518A30Commands.Trigger));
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
        Assert.Equal(8, instrument.QueryCount);
    }

    [Theory]
    [InlineData("ATOL")]
    [InlineData("PTOL")]
    [InlineData("ABS")]
    public async Task RunAsync_CompensatedValueUsesInclusiveBoundsForEveryMode(string mode)
    {
        FakeInstrument lower = new("CH01,-10,+01;CH02,-12,+01");
        FakeInstrument upper = new("CH01,-13,+01;CH02,-13,+01");
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.ComparatorMode = mode;
        profile.Channels[0].Compensation = 10;
        profile.Channels[0].LowerLimit = 20;
        profile.Channels[0].UpperLimit = 22;
        profile.Channels[1].Compensation = 10;
        profile.Channels[1].LowerLimit = 20;
        profile.Channels[1].UpperLimit = 22;
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome ok = await runner.RunAsync(Station(), profile, lower, CancellationToken.None);
        InternalResistanceSubStationRunOutcome ng = await runner.RunAsync(Station(), profile, upper, CancellationToken.None);

        Assert.Equal(new[] { 20d, 22d }, ok.Result.Channels.Select(c => c.Value.GetValueOrDefault()));
        Assert.All(ok.Result.Channels, c => Assert.True(c.IsOk));
        Assert.Equal(new[] { 23d, 23d }, ng.Result.Channels.Select(c => c.Value.GetValueOrDefault()));
        Assert.All(ng.Result.Channels, c => Assert.False(c.IsOk));
    }

    [Fact]
    public async Task RunAsync_AppliesChannelCorrection_AndJudgesByLimitsIgnoringInstrumentStatus()
    {
        FakeInstrument instrument = new("CH01,-2.0,+00;CH02,3.0,+01");
        InternalResistanceProfileSection profile = ProfileWith(2);
        profile.Channels[0].Compensation = 1;
        profile.Channels[0].CorrectionK = 2;
        profile.Channels[0].CorrectionB = 1;
        profile.Channels[0].LowerLimit = 7;
        profile.Channels[0].UpperLimit = 7;
        profile.Channels[1].CorrectionB = 5;
        profile.Channels[1].LowerLimit = 8;
        profile.Channels[1].UpperLimit = 8;
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), profile, instrument, CancellationToken.None);

        Assert.True(outcome.Result.IsOk);
        Assert.Equal(new[] { 7d, 8d }, outcome.Result.Channels.Select(c => c.Value.GetValueOrDefault()));
        Assert.All(outcome.Result.Channels, c => Assert.True(c.IsOk));
        Assert.Equal(-2.0, outcome.Result.Channels[0].RawValue);
    }

    [Fact]
    public async Task RunAsync_PrepareFailureHasZeroAttemptsAndCompleteNgRows()
    {
        FakeInstrument instrument = new() { ThrowOnSend = new InvalidOperationException("configure failed") };
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));
        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(Station(), ProfileWith(2), instrument, CancellationToken.None);

        Assert.Equal(0, outcome.Result.Attempts);
        Assert.Equal(new[] { 1, 2 }, outcome.Result.Channels.Select(c => c.ChannelId));
        Assert.All(outcome.Result.Channels, c => { Assert.Equal(0, c.Value); Assert.False(c.IsOk); });
        Assert.Equal(0, instrument.QueryCount);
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
        Assert.Equal(0, outcome.Result.Attempts);
    }

    [Fact]
    public async Task RunAsync_TriggerTimeout_ReturnsFailureWithAttempts()
    {
        FakeInstrument instrument = new() { ThrowOnQueryCommand = Th2518A30Commands.Trigger };
        InternalResistanceSubStationRunner runner = new(new SemaphoreSlim(1, 1));

        InternalResistanceSubStationRunOutcome outcome = await runner.RunAsync(
            Station(), ProfileWith(1), instrument, CancellationToken.None);

        Assert.False(outcome.Result.IsOk);
        Assert.Contains("模拟触发超时", outcome.Error);
        Assert.Equal(1, outcome.Result.Attempts);
        Assert.Equal(2, instrument.QueryCount);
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
        public Dictionary<int, string> ChannelStates { get; } = [];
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
            if (command.StartsWith("CHAN", StringComparison.OrdinalIgnoreCase)
                && command.EndsWith(":STAT?", StringComparison.Ordinal))
            {
                string digits = command[4..^6];
                string state = int.TryParse(digits, out int id) && ChannelStates.TryGetValue(id, out string? configured)
                    ? configured
                    : "1";
                return Task.FromResult(state);
            }
            if (string.Equals(command, Th2518A30Commands.Trigger, StringComparison.Ordinal))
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
