using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.UI;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Testing;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class CapacitanceEngineTests
{
    private const string OneNanoFarad = "+1.000000E-09,+0.000000E+00,+0";

    [Theory]
    [InlineData("1pF", 1e-12)]
    [InlineData("1000nF", 1e-6)]
    [InlineData("2.5uF", 2.5e-6)]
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
    [InlineData("C=2.5uF")]
    public void LcrParser_RejectsMissingOrNonCapacitanceValues(string response)
        => Assert.False(LcrResponseParser.TryParseFarads(response, out _, out _));

    [Fact]
    public void LcrFetchParser_ParsesManualThreeFieldResponse()
    {
        Assert.True(LcrResponseParser.TryParseFetch("+1.234567E-09,+5.000000E-04,+0", "CPD",
            out LcrFetchResult? result, out string? error));
        Assert.Null(error);
        Assert.NotNull(result);
        Assert.Equal(1.234567e-9, result!.PrimaryValue, 15);
        Assert.Equal(5e-4, result.SecondaryValue, 15);
        Assert.Equal(0, result.StatusCode);
    }

    [Fact]
    public void LcrFetchParser_ConvertsUnitSuffixAndRejectsUnitMismatch()
    {
        Assert.True(LcrResponseParser.TryParseFetch("1.5nF,0.02,0", "CPD", out LcrFetchResult? parsed, out _));
        Assert.Equal(1.5e-9, parsed!.PrimaryValue, 15);
        Assert.False(LcrResponseParser.TryParseFetch("1.5nF,0.02,0", "LPD", out _, out string? error));
        Assert.Contains("单位不匹配", error);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("+2")]
    [InlineData("+3")]
    [InlineData("+4")]
    public void LcrFetchParser_RejectsAbnormalStatus(string status)
    {
        Assert.False(LcrResponseParser.TryParseFetch($"1.0E-09,0.1,{status}", "CPD", out _, out string? error));
        Assert.Contains("状态码", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.0E-09,0.1")]
    [InlineData("1.0E-09,0.1,abc")]
    [InlineData("abc,0.1,0")]
    [InlineData("1.0E-09,abc,0")]
    public void LcrFetchParser_RejectsMalformedResponse(string raw)
        => Assert.False(LcrResponseParser.TryParseFetch(raw, "CPD", out _, out _));

    [Theory]
    [InlineData("10OHM", "10")]
    [InlineData("1.2kOHM", "1200")]
    public void LcrQuantityParser_ParsesNumbersAndOhmSuffixes(string text, string expected)
    {
        Assert.True(LcrResponseParser.TryParseQuantity(text, out double value, out string? dimension, out _));
        Assert.Equal(double.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value, 9);
        Assert.Equal("OHM", dimension);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(30000, true)]
    [InlineData(20000, false)]
    public void LcrManualRange_MustMatchManualTable(double ohm, bool expected)
        => Assert.Equal(expected, LcrCommands.IsValidManualRange(ohm));

    [Fact]
    public void LcrValidation_RejectsOutOfManualRanges()
    {
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.FrequencyHz = 10;
        profile.AcVoltage = 3;
        profile.MeasurementFunction = "UNKNOWN";
        profile.AutoRange = false;
        profile.ManualRangeOhm = 12345;
        profile.Aperture = (LcrAperture)99;
        profile.TriggerSource = (LcrTriggerSource)99;

        IReadOnlyList<SectionValidationError> errors = new LcrSerialEngine().ValidateProfile(profile);

        Assert.Contains(errors, e => e.Key == "RT_Err_Frequency" && e.Member == nameof(profile.FrequencyHz));
        Assert.Contains(errors, e => e.Key == "RT_Err_AcVoltage" && e.Member == nameof(profile.AcVoltage));
        Assert.Contains(errors, e => e.Key == "RT_Err_MeasureFunction" && e.Member == nameof(profile.MeasurementFunction));
        Assert.Contains(errors, e => e.Key == "RT_Err_ManualRange" && e.Member == nameof(profile.ManualRangeOhm));
        Assert.Contains(errors, e => e.Key == "RT_Err_Aperture" && e.Member == nameof(profile.Aperture));
        Assert.Contains(errors, e => e.Key == "RT_Err_TriggerSource" && e.Member == nameof(profile.TriggerSource));
    }

    [Fact]
    public async Task LcrInvalidProfile_FailsClosed_WithoutSendingAnything()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.FrequencyHz = 0;

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
    }

    [Fact]
    public async Task LcrEngine_SkipsMatchingSettings_TriggersAndStoresFarads()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal([LcrCommands.Trigger], instrument.SentCommands);
        Assert.Equal(
        [
            LcrCommands.FrequencyQuery,
            LcrCommands.AcVoltageQuery,
            LcrCommands.FunctionQuery,
            LcrCommands.RangeAutoQuery,
            LcrCommands.ApertureQuery,
            LcrCommands.TriggerSourceQuery,
            LcrCommands.FetchQuery
        ], instrument.QueriedCommands);
        Assert.Equal(1e-9, Assert.Single(result.Readings).RawValue!.Value, 15);
        Assert.Equal(1e-9, result.Readings[0].Value!.Value, 15);
        Assert.Equal("F", result.Readings[0].Unit);
    }

    [Fact]
    public async Task LcrEngine_WritesChangedSettings_ConfirmsEachAndTriggers()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.FrequencyHz = 2000;
        profile.AcVoltage = 0.5;
        profile.MeasurementFunction = "CSRS";
        profile.AutoRange = false;
        profile.ManualRangeOhm = 10000;
        profile.Aperture = LcrAperture.Slow;
        profile.TriggerSource = LcrTriggerSource.Internal;
        profile.Channels[0].RangeText = "[0.5e-9,2e-9]";

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal(
        [
            "FREQ 2000",
            "VOLT 0.5",
            "FUNC:IMP CSRS",
            "FUNC:IMP:RANG:AUTO OFF",
            "FUNC:IMP:RANG 10000OHM",
            "APER SLOW",
            "TRIG:SOUR INT",
            "TRIG"
        ], instrument.SentCommands);
        Assert.Equal(14, instrument.QueriedCommands.Count(cmd => cmd.EndsWith('?') && cmd != LcrCommands.FetchQuery));
        Assert.Equal(1, instrument.QueriedCommands.Count(cmd => cmd == LcrCommands.FetchQuery));
    }

    [Fact]
    public async Task LcrEngine_SettingConfirmationFailure_BlocksTrigger()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        instrument.Responses["VOLT?"] = "9.000000E+00";
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Contains("VOLT 设置后确认失败", result.Error);
        Assert.Equal(["VOLT 1"], instrument.SentCommands);
        Assert.DoesNotContain(LcrCommands.Trigger, instrument.SentCommands);
    }

    [Fact]
    public async Task LcrEngine_AppliesCompensationAndRangeStringJudgment()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+2.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.Compensation = 1e-9;
        profile.Channels[0].Compensation = 0.5e-9;
        profile.Channels[0].RangeText = "[3.6e-9,4e-9]";

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Ng, result.Outcome);
        CapacitanceReading reading = Assert.Single(result.Readings);
        Assert.Equal(2e-9, reading.RawValue!.Value, 15);
        Assert.Equal(3.5e-9, reading.Value!.Value, 15);
        Assert.False(reading.IsOk);
    }

    [Fact]
    public async Task LcrEngine_InvalidFetchStatus_ReturnsInvalidWithErrorReadings()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("9.9E+37,9.9E+37,+3");
        await instrument.ConnectAsync();

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, CapacitanceProfile(), profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Contains("信号源过载", result.Error);
        Assert.False(Assert.Single(result.Readings).IsOk);
    }

    [Fact]
    public async Task LcrEngine_WrongInstrumentType_DoesNotTouchInstrument()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad, "TH2690");
        await instrument.ConnectAsync();

        CapacitanceRunResult result = await new LcrSerialEngine().RunAsync(
            instrument, CapacitanceProfile(), profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
    }

    [Fact]
    public void LcrDebugCommands_AreStructuredWhitelist()
    {
        IReadOnlyList<CapacitanceDebugCommand> commands = new LcrSerialEngine().GetDebugCommands();

        Assert.Contains(commands, c => c.Command == LcrCommands.FetchQuery && c.Query);
        Assert.Contains(commands, c => c.Command == LcrCommands.Trigger && !c.Query);
        Assert.Contains(commands, c => c.Command == LcrCommands.Abort && !c.Query);
        Assert.DoesNotContain(commands, c => c.Command.Contains("FREQ ", StringComparison.Ordinal));
        Assert.DoesNotContain(commands, c => c.Command.StartsWith("CHAN", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RangeString_MultiSegmentAndOpenBoundaryJudge()
    {
        CapacitanceChannelConfig channel = CapacitanceDefinition.Channel(1, 0, 1, true);
        channel.RangeText = "[0,1e-9);[2e-9,3e-9]";

        Assert.False(CapacitanceEngineSupport.InRange(channel, 1e-9));
        Assert.True(CapacitanceEngineSupport.InRange(channel, 0.5e-9));
        Assert.True(CapacitanceEngineSupport.InRange(channel, 3e-9));
        Assert.False(CapacitanceEngineSupport.InRange(channel, 3.1e-9));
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
    public async Task Runner_RetriesNgUntilOk_AndReleasesEachAttempt()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.NgRetryCount = 2;
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ng), EngineResult(profile, CapacitanceOutcome.Ok)]);
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult result = await runner.RunAsync(instrument: instrument, profile: profile,
            subStation: profileStation());

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["Prepare", "Run", "Release", "Prepare", "Run", "Release"], engine.Calls);
    }

    [Fact]
    public async Task Runner_StopsNgRetryAfterConfiguredCountExhausted()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.NgRetryCount = 1;
        LifecycleEngine engine = new([
            EngineResult(profile, CapacitanceOutcome.Ng),
            EngineResult(profile, CapacitanceOutcome.Ng),
            EngineResult(profile, CapacitanceOutcome.Ok)
        ]);
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument);

        Assert.Equal(CapacitanceOutcome.Ng, result.Outcome);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(["Prepare", "Run", "Release", "Prepare", "Run", "Release"], engine.Calls);
    }

    [Fact]
    public async Task Runner_DoesNotRetryInvalidOutcomeOrWhenRetryCountIsZero()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        CapacitanceProfileSection invalidProfile = CapacitanceProfile();
        invalidProfile.NgRetryCount = 2;
        LifecycleEngine invalidEngine = new([
            EngineResult(invalidProfile, CapacitanceOutcome.Invalid),
            EngineResult(invalidProfile, CapacitanceOutcome.Ok)
        ]);
        CapacitanceRunResult invalid = await new CapacitanceSubStationRunner(CapacitanceDefinition.Instance, invalidEngine)
            .RunAsync(invalidProfile, profileStation(), instrument);

        CapacitanceProfileSection zeroProfile = CapacitanceProfile();
        zeroProfile.NgRetryCount = 0;
        LifecycleEngine zeroEngine = new([
            EngineResult(zeroProfile, CapacitanceOutcome.Ng),
            EngineResult(zeroProfile, CapacitanceOutcome.Ok)
        ]);
        CapacitanceRunResult zero = await new CapacitanceSubStationRunner(CapacitanceDefinition.Instance, zeroEngine)
            .RunAsync(zeroProfile, profileStation(), instrument);

        Assert.Equal(CapacitanceOutcome.Invalid, invalid.Outcome);
        Assert.Equal(1, invalid.Attempts);
        Assert.Equal(["Prepare", "Run", "Release"], invalidEngine.Calls);
        Assert.Equal(CapacitanceOutcome.Ng, zero.Outcome);
        Assert.Equal(1, zero.Attempts);
        Assert.Equal(["Prepare", "Run", "Release"], zeroEngine.Calls);
    }

    [Fact]
    public async Task Runner_UnconfirmedSafetyLatchesFaultAndRequiresRecovery()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        CapacitanceProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ng, safetyConfirmed: false)])
        {
            RequiresSafetyConfirmation = true,
            LatchesSafetyFault = true,
            RecoverySafe = false
        };
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult first = await runner.RunAsync(profile, profileStation(), instrument);
        CapacitanceRunResult second = await runner.RunAsync(profile, profileStation(), instrument);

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
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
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
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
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
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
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
        => CapacitanceDefinition.Instance.CreateProfile();

    private static CapacitanceSubStation profileStation() => new()
    {
        Name = "工位1",
        Enabled = true
    };
}
