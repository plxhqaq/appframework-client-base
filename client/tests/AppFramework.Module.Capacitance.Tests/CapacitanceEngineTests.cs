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
    public void Uc2836BParser_ConvertsUnitsToFarads(string response, double expected)
    {
        Assert.True(Uc2836BResponseParser.TryParseFarads(response, out double actual, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, actual, 12);
    }

    [Theory]
    [InlineData("")]
    [InlineData("OK")]
    [InlineData("1ohm")]
    [InlineData("NaN F")]
    [InlineData("C=2.5uF")]
    public void Uc2836BParser_RejectsMissingOrNonCapacitanceValues(string response)
        => Assert.False(Uc2836BResponseParser.TryParseFarads(response, out _, out _));

    [Fact]
    public void Uc2836BFetchParser_ParsesManualThreeFieldResponse()
    {
        Assert.True(Uc2836BResponseParser.TryParseFetch("+1.234567E-09,+5.000000E-04,+0", "CPD",
            out Uc2836BFetchResult? result, out string? error));
        Assert.Null(error);
        Assert.NotNull(result);
        Assert.Equal(1.234567e-9, result!.PrimaryValue, 15);
        Assert.Equal(5e-4, result.SecondaryValue, 15);
        Assert.Equal(0, result.StatusCode);
    }

    [Fact]
    public void Uc2836BFetchParser_ConvertsUnitSuffixAndRejectsUnitMismatch()
    {
        Assert.True(Uc2836BResponseParser.TryParseFetch("1.5nF,0.02,0", "CPD", out Uc2836BFetchResult? parsed, out _));
        Assert.Equal(1.5e-9, parsed!.PrimaryValue, 15);
        Assert.False(Uc2836BResponseParser.TryParseFetch("1.5nF,0.02,0", "LPD", out _, out string? error));
        Assert.Contains("单位不匹配", error);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("+2")]
    [InlineData("+3")]
    [InlineData("+4")]
    public void Uc2836BFetchParser_RejectsAbnormalStatus(string status)
    {
        Assert.False(Uc2836BResponseParser.TryParseFetch($"1.0E-09,0.1,{status}", "CPD", out _, out string? error));
        Assert.Contains("状态码", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.0E-09,0.1")]
    [InlineData("1.0E-09,0.1,abc")]
    [InlineData("abc,0.1,0")]
    [InlineData("1.0E-09,abc,0")]
    public void Uc2836BFetchParser_RejectsMalformedResponse(string raw)
        => Assert.False(Uc2836BResponseParser.TryParseFetch(raw, "CPD", out _, out _));

    [Theory]
    [InlineData("10OHM", "10")]
    [InlineData("1.2kOHM", "1200")]
    public void Uc2836BQuantityParser_ParsesNumbersAndOhmSuffixes(string text, string expected)
    {
        Assert.True(Uc2836BResponseParser.TryParseQuantity(text, out double value, out string? dimension, out _));
        Assert.Equal(double.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value, 9);
        Assert.Equal("OHM", dimension);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(30000, true)]
    [InlineData(20000, false)]
    public void Uc2836BManualRange_MustMatchManualTable(double ohm, bool expected)
        => Assert.Equal(expected, Uc2836BCommands.IsValidManualRange(ohm));

    [Fact]
    public void Uc2836BValidation_RejectsOutOfManualRanges()
    {
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.FrequencyHz = 10;
        profile.AcVoltage = 3;
        profile.MeasurementFunction = "UNKNOWN";
        profile.AutoRange = false;
        profile.ManualRangeOhm = 12345;
        profile.Aperture = (Uc2836BAperture)99;
        profile.TriggerSource = (Uc2836BTriggerSource)99;

        IReadOnlyList<SectionValidationError> errors = new Uc2836BEngine().ValidateProfile(profile);

        Assert.Contains(errors, e => e.Key == "RT_Err_Frequency" && e.Member == nameof(profile.FrequencyHz));
        Assert.Contains(errors, e => e.Key == "RT_Err_AcVoltage" && e.Member == nameof(profile.AcVoltage));
        Assert.Contains(errors, e => e.Key == "RT_Err_MeasureFunction" && e.Member == nameof(profile.MeasurementFunction));
        Assert.Contains(errors, e => e.Key == "RT_Err_ManualRange" && e.Member == nameof(profile.ManualRangeOhm));
        Assert.Contains(errors, e => e.Key == "RT_Err_Aperture" && e.Member == nameof(profile.Aperture));
        Assert.Contains(errors, e => e.Key == "RT_Err_TriggerSource" && e.Member == nameof(profile.TriggerSource));
    }

    [Fact]
    public async Task Uc2836BInvalidProfile_FailsClosed_WithoutSendingAnything()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.FrequencyHz = 0;

        CapacitanceRunResult result = await new Uc2836BEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
    }

    [Fact]
    public async Task Uc2836BEngine_SendsProfileSettingsDirectly_TriggersAndStoresFarads()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();

        CapacitanceRunResult result = await new Uc2836BEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal(
        [
            "FREQ 1000",
            "VOLT 1",
            "FUNC:IMP CPD",
            "FUNC:IMP:RANG:AUTO ON",
            "APER MED",
            "TRIG:SOUR BUS",
            Uc2836BCommands.Trigger
        ], instrument.SentCommands);
        Assert.Equal([Uc2836BCommands.FetchQuery], instrument.QueriedCommands);
        Assert.Equal(1e-9, Assert.Single(result.Readings).RawValue!.Value, 15);
        Assert.Equal(1e-9, result.Readings[0].Value!.Value, 15);
        Assert.Equal("F", result.Readings[0].Unit);
    }

    [Fact]
    public async Task Uc2836BEngine_WritesChangedSettings_DirectlyAndTriggers()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.FrequencyHz = 2000;
        profile.AcVoltage = 0.5;
        profile.MeasurementFunction = "CSRS";
        profile.AutoRange = false;
        profile.ManualRangeOhm = 10000;
        profile.Aperture = Uc2836BAperture.Slow;
        profile.TriggerSource = Uc2836BTriggerSource.Internal;
        profile.Channels[0].RangeText = "[0.5e-9,2e-9]";

        CapacitanceRunResult result = await new Uc2836BEngine().RunAsync(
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
        Assert.Equal([Uc2836BCommands.FetchQuery], instrument.QueriedCommands);
    }

    [Fact]
    public async Task Uc2836BEngine_ConvertsToDisplayUnit_BeforeCorrectionAndRangeStringJudgment()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+2.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.DisplayUnit = "nF";
        profile.Channels[0].CorrectionK = 2;
        profile.Channels[0].CorrectionB = 0.5;
        profile.Channels[0].RangeText = "[4.4,4.6]";

        CapacitanceRunResult result = await new Uc2836BEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Ok, result.Outcome);
        Assert.Equal("nF", result.DisplayUnit);
        CapacitanceReading reading = Assert.Single(result.Readings);
        Assert.Equal(2e-9, reading.RawValue!.Value, 15);
        Assert.Equal(4.5, reading.Value!.Value, 12);
        Assert.Equal("nF", reading.Unit);
        Assert.True(reading.IsOk);
    }

    [Fact]
    public async Task Uc2836BEngine_DisplayUnitJudgesConvertedValue_AsNgOutsideRange()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+2.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        CapacitanceProfileSection profile = CapacitanceProfile();
        profile.DisplayUnit = "μF";
        profile.Channels[0].RangeText = "[1,2]";

        CapacitanceRunResult result = await new Uc2836BEngine().RunAsync(
            instrument, profile, profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Ng, result.Outcome);
        CapacitanceReading reading = Assert.Single(result.Readings);
        Assert.Equal(0.002, reading.Value!.Value, 15);
        Assert.False(reading.IsOk);
    }

    [Fact]
    public void CapacitanceUnits_ConvertRangeText_KeepsSegmentsAndBounds()
    {
        Assert.Equal("[1000,2000)", CapacitanceUnits.ConvertRangeText("[1,2)", "nF", "pF"));
        Assert.Equal("[500,1000];[1500,2000]", CapacitanceUnits.ConvertRangeText("[0.5,1];[1.5,2]", "μF", "nF"));
        Assert.Equal("", CapacitanceUnits.ConvertRangeText("", "nF", "pF"));
        Assert.Equal("bad", CapacitanceUnits.ConvertRangeText("bad", "nF", "pF"));
        Assert.Equal("[1,2]", CapacitanceUnits.ConvertRangeText("[1,2]", "nF", "nF"));
    }

    [Fact]
    public async Task Uc2836BEngine_InvalidFetchStatus_ReturnsInvalidWithErrorReadings()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("9.9E+37,9.9E+37,+3");
        await instrument.ConnectAsync();

        CapacitanceRunResult result = await new Uc2836BEngine().RunAsync(
            instrument, CapacitanceProfile(), profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Contains("信号源过载", result.Error);
        Assert.False(Assert.Single(result.Readings).IsOk);
    }

    [Fact]
    public async Task Uc2836BEngine_WrongInstrumentType_DoesNotTouchInstrument()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad, "TH2690");
        await instrument.ConnectAsync();

        CapacitanceRunResult result = await new Uc2836BEngine().RunAsync(
            instrument, CapacitanceProfile(), profileStation(), CancellationToken.None);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(0, instrument.QueryCount);
    }

    [Fact]
    public void Uc2836BDebugCommands_AreStructuredWhitelist()
    {
        IReadOnlyList<CapacitanceDebugCommand> commands = new Uc2836BEngine().GetDebugCommands();

        Assert.Contains(commands, c => c.Command == Uc2836BCommands.FetchQuery && c.Query);
        Assert.Contains(commands, c => c.Command == Uc2836BCommands.Trigger && !c.Query);
        Assert.Contains(commands, c => c.Command == Uc2836BCommands.Abort && !c.Query);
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
    public async Task Runner_ReleaseFailurePreservesReadingsAndMarksInvalid()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        CapacitanceProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ok)])
        {
            ReleaseError = "模拟放电失败"
        };
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument);

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Equal(1, result.Attempts);
        Assert.Single(result.Readings);
        Assert.Contains("模拟放电失败", result.Error);
    }

    [Fact]
    public async Task Runner_ReleaseTimeoutMarksInvalidWithoutWaitingForEngine()
    {
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument(OneNanoFarad);
        CapacitanceProfileSection profile = CapacitanceProfile();
        LifecycleEngine engine = new([EngineResult(profile, CapacitanceOutcome.Ok)])
        {
            Release = _ => new TaskCompletionSource().Task
        };
        CapacitanceSubStationRunner runner = new(CapacitanceDefinition.Instance, engine);

        CapacitanceRunResult result = await runner.RunAsync(profile, profileStation(), instrument)
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(CapacitanceOutcome.Invalid, result.Outcome);
        Assert.Contains("释放超时", result.Error);
    }

    private static CapacitanceRunResult EngineResult(CapacitanceProfileSection profile,
        CapacitanceOutcome outcome)
    {
        CapacitanceChannelConfig channel = profile.Channels[0];
        return new("工位1", string.Empty, DateTimeOffset.Now, DateTimeOffset.Now,
            [new CapacitanceReading(1, "CH1", 1e-6, 1e-6, channel.LowerLimit, channel.UpperLimit,
                outcome == CapacitanceOutcome.Ok, Error: outcome == CapacitanceOutcome.Ok ? null : "stub")],
            outcome);
    }

    private sealed class LifecycleEngine(IReadOnlyList<CapacitanceRunResult> results) : ICapacitanceEngine
    {
        private int _index;
        public List<string> Calls { get; } = [];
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
    }

    private static CapacitanceProfileSection CapacitanceProfile()
        => CapacitanceDefinition.Instance.CreateProfile();

    private static CapacitanceSubStation profileStation() => new()
    {
        Name = "工位1",
        Enabled = true
    };
}
