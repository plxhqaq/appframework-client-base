using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceEngineTests
{
    [Fact]
    public async Task Run_ChecksMetersRunsSingleMeasurement_AndJudgesRange()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnFrames.Clear();
        instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(5e9));
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        Th2690InsulationEngine engine = new();

        InsulationResistanceRunResult result = await engine.RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        InsulationResistanceReading reading = Assert.Single(result.Readings);
        Assert.Equal(5e9, reading.Value);
        Assert.Equal(5e9, reading.RawValue);
        Assert.True(reading.IsOk);
        Assert.Equal(
        [
            Th2690Commands.AmmeterOn,
            Th2690Commands.SourceOn,
            Th2690Commands.Run,
            Th2690Commands.Stop
        ], instrument.SentCommands);
        Assert.Equal(
        [
            Th2690Commands.AmmeterFunctionQuery,
            Th2690Commands.SourceFunctionQuery,
            Th2690Commands.FetchAllWithStatusQuery
        ], instrument.QueriedCommands);
        Assert.Equal(1, instrument.AutoReturnCalls);

        await engine.ReleaseAsync(instrument, profile, Station());
        Assert.Equal(Th2690Commands.Stop, instrument.SentCommands[^1]);
        Assert.DoesNotContain(Th2690Commands.SourceOff, instrument.SentCommands);
        Assert.DoesNotContain(Th2690Commands.AmmeterOff, instrument.SentCommands);
    }

    [Fact]
    public async Task Run_ByDuration_UsesContinuousMeasurement_SingleRunAndRepeatedFetch()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnFrames.Clear();
        instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(1e9));
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.Th2690.SamplingMode = Th2690SamplingMode.ByDuration;
        profile.Th2690.SamplingDurationSeconds = 1;
        profile.Th2690.SamplingIntervalSeconds = 1;

        InsulationResistanceRunResult result = await new Th2690InsulationEngine()
            .RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        Assert.Equal(1, instrument.SentCommands.Count(c => c == Th2690Commands.Run));
        Assert.True(instrument.AutoReturnCalls >= 2);
    }

    [Fact]
    public async Task Run_AggregatesSamplesByCount()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnFrames.Clear();
        instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(1e9));
        instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(3e9));
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
        profile.Th2690.SampleCount = 2;
        profile.Th2690.SamplingIntervalSeconds = 1;
        profile.Th2690.Aggregation = Th2690AggregationMode.Average;

        InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        InsulationResistanceReading reading = Assert.Single(result.Readings);
        Assert.Equal(2e9, reading.RawValue);
        Assert.Equal(2e9, reading.Value);
        Assert.Equal(
        [
            Th2690Commands.AmmeterOn,
            Th2690Commands.SourceOn,
            Th2690Commands.Run,
            Th2690Commands.Stop,
            Th2690Commands.Run,
            Th2690Commands.Stop
        ], instrument.SentCommands);
    }

    [Fact]
    public async Task Run_ConvertsToDisplayUnit_ThenAppliesChannelLinearCorrection()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.DisplayUnit = "MΩ";
        profile.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
        profile.Th2690.SampleCount = 1;
        profile.Channels[0].RangeText = "[0,10000]";
        profile.Channels[0].LowerLimit = 0;
        profile.Channels[0].UpperLimit = 10000;

        (double K, double B, double Expected)[] cases =
        [
            (1, 0, 1000),
            (2, 0, 2000),
            (2, 1, 2001),
            (0.5, -15, 485)
        ];
        foreach ((double k, double b, double expected) in cases)
        {
            FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
            await instrument.ConnectAsync();
            instrument.AutoReturnFrames.Clear();
            instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(1e9));
            profile.Channels[0].CorrectionK = k;
            profile.Channels[0].CorrectionB = b;

            InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());

            Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
            Assert.Equal("MΩ", result.DisplayUnit);
            InsulationResistanceReading reading = Assert.Single(result.Readings);
            Assert.Equal(1e9, reading.RawValue);
            Assert.Equal(expected, reading.Value!.Value, 6);
        }
    }

    [Fact]
    public async Task Run_UsesFrameworkRangeStringForMultiSegmentJudgment()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnFrames.Clear();
        instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(5e9));
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
        profile.Th2690.SampleCount = 1;
        profile.Channels[0].RangeText = "[1E6,2E9];[4E9,6E9]";

        InsulationResistanceRunResult ok = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());
        Assert.Equal(InsulationResistanceOutcome.Ok, ok.Outcome);

        instrument.AutoReturnFrames[0] = InsulationResistanceFakes.Frame(3e9);
        InsulationResistanceRunResult ng = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());
        Assert.Equal(InsulationResistanceOutcome.Ng, ng.Outcome);
        Assert.False(Assert.Single(ng.Readings).IsOk);
    }

    [Fact]
    public async Task Run_InvalidFrame_InstrumentError_OrEmptyFrames_ReturnInvalid()
    {
        (Action<FakeInstrument> Arrange, string Expected)[] cases =
        [
            (i => i.AutoReturnFrames.Clear(), "响应为空"),
            (i => i.AutoReturnFrames[0] = InsulationResistanceFakes.Frame(0, 6), "错误码 6"),
            (i => i.AutoReturnFrames[0] = InsulationResistanceFakes.Frame(0, invalidMarker: "--.--"), "无有效电阻读数")
        ];
        foreach ((Action<FakeInstrument> arrange, string expected) in cases)
        {
            FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
            await instrument.ConnectAsync();
            instrument.AutoReturnFrames.Clear();
            instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(1e9));
            arrange(instrument);
            InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
            profile.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
            profile.Th2690.SampleCount = 1;

            InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());

            Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
            Assert.Contains(expected, result.Error);
            Assert.False(Assert.Single(result.Readings).IsOk);
        }
    }

    [Fact]
    public async Task Run_QueryFailure_ReturnsFailureAfterCleanup()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnException = new InvalidOperationException("模拟查询失败");
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();

        InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.Contains("模拟查询失败", result.Error);
        Assert.Equal(
            [Th2690Commands.AmmeterOn, Th2690Commands.SourceOn, Th2690Commands.Run, Th2690Commands.Stop],
            instrument.SentCommands);
    }

    [Fact]
    public async Task Run_OnlyChecksMeterState_DoesNotQuerySettings_AndTurnsOnOnlyWhenOff()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.QueryResponses[Th2690Commands.ResistanceSpeedQuery] = "FAST";
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        Th2690InsulationEngine engine = new();

        InsulationResistanceRunResult result = await engine.RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        Assert.Equal(
        [
            Th2690Commands.AmmeterOn,
            Th2690Commands.SourceOn,
            Th2690Commands.Run,
            Th2690Commands.Stop
        ], instrument.SentCommands);
        Assert.Equal(
        [
            Th2690Commands.AmmeterFunctionQuery,
            Th2690Commands.SourceFunctionQuery,
            Th2690Commands.FetchAllWithStatusQuery
        ], instrument.QueriedCommands);
        Assert.DoesNotContain(Th2690Commands.ResistanceSpeedQuery, instrument.QueriedCommands);
        Assert.DoesNotContain(Th2690Commands.ResistanceRangeQuery, instrument.QueriedCommands);
        Assert.DoesNotContain(Th2690Commands.SourceValueQuery, instrument.QueriedCommands);

        instrument.SentCommands.Clear();
        instrument.QueriedCommands.Clear();
        InsulationResistanceRunResult second = await engine.RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ok, second.Outcome);
        Assert.Equal([Th2690Commands.Run, Th2690Commands.Stop], instrument.SentCommands);
        Assert.Equal(
        [
            Th2690Commands.AmmeterFunctionQuery,
            Th2690Commands.SourceFunctionQuery,
            Th2690Commands.FetchAllWithStatusQuery
        ], instrument.QueriedCommands);
    }

    [Fact]
    public async Task SettingWriter_SendsProfileCommandsDirectly()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), TimeSpan.FromMilliseconds(200));

        await writer.ApplyProfileAsync(InsulationResistanceFakesProfiles.ValidProfile().Th2690);

        Assert.Equal(12, writer.WriteCount);
        Assert.Equal(0, writer.SkippedCount);
        Assert.Equal(12, instrument.SentCommands.Count);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(
        [
            Th2690Commands.FunctionResistance,
            Th2690Commands.CalculationMode("VM"),
            Th2690Commands.GroundMode("CCOM"),
            Th2690Commands.CurrentLimitResistor("HIGH"),
            Th2690Commands.SourceOffState("HIGHZ"),
            Th2690Commands.SourceRange(1),
            Th2690Commands.ResistanceRange(1),
            Th2690Commands.ResistanceSpeed("SLOW"),
            Th2690Commands.TriggerDelay(0),
            Th2690Commands.SourceStartDelay(0),
            Th2690Commands.MeasureModeSingle,
            Th2690Commands.AutoReturnOff
        ], instrument.SentCommands);
    }

    [Fact]
    public async Task SettingWriter_ManualRange_WithDifferentVoltage_TurnsOffThenWritesThenTurnsOn()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.QueryResponses[Th2690Commands.SourceValueQuery] = "5";
        Th2690ProfileSettings settings = InsulationResistanceFakesProfiles.ValidProfile().Th2690;
        settings.ResistanceRange = 11;
        settings.SourceVoltageV = 100;
        Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), TimeSpan.FromMilliseconds(200));

        await writer.ApplyProfileAsync(settings);

        Assert.Equal([Th2690Commands.SourceValueQuery], instrument.QueriedCommands);
        Assert.Equal(17, writer.WriteCount);
        Assert.Equal(0, writer.SkippedCount);
        Assert.Equal(Th2690Commands.SourceOff, instrument.SentCommands[0]);
        Assert.Equal(Th2690Commands.AmmeterOff, instrument.SentCommands[1]);
        Assert.Equal(Th2690Commands.AmmeterOn, instrument.SentCommands[^2]);
        Assert.Equal(Th2690Commands.SourceOn, instrument.SentCommands[^1]);
        int rangeIndex = instrument.SentCommands.IndexOf(Th2690Commands.ResistanceRange(11));
        int valueIndex = instrument.SentCommands.IndexOf(Th2690Commands.SourceValue(100));
        Assert.True(rangeIndex > 1);
        Assert.True(valueIndex > rangeIndex);
        Assert.True(instrument.SentCommands.Count - 2 > valueIndex);
    }

    [Fact]
    public async Task SettingWriter_ManualRange_WithSameVoltage_SkipsVoltageAndDoesNotCycleMeters()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.QueryResponses[Th2690Commands.SourceValueQuery] = "1.000000E+02";
        Th2690ProfileSettings settings = InsulationResistanceFakesProfiles.ValidProfile().Th2690;
        settings.ResistanceRange = 11;
        settings.SourceVoltageV = 100;
        Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), TimeSpan.FromMilliseconds(200));

        await writer.ApplyProfileAsync(settings);

        Assert.Equal([Th2690Commands.SourceValueQuery], instrument.QueriedCommands);
        Assert.Equal(1, writer.SkippedCount);
        Assert.Equal(12, writer.WriteCount);
        Assert.DoesNotContain(Th2690Commands.SourceValue(100), instrument.SentCommands);
        Assert.DoesNotContain(Th2690Commands.SourceOff, instrument.SentCommands);
        Assert.DoesNotContain(Th2690Commands.AmmeterOff, instrument.SentCommands);
        Assert.DoesNotContain(Th2690Commands.AmmeterOn, instrument.SentCommands);
        Assert.DoesNotContain(Th2690Commands.SourceOn, instrument.SentCommands);
    }

    [Fact]
    public async Task SettingWriter_NonManualRange_DoesNotQueryOrWriteVoltage()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.QueryResponses[Th2690Commands.SourceValueQuery] = "5";
        Th2690ProfileSettings settings = InsulationResistanceFakesProfiles.ValidProfile().Th2690;
        settings.ResistanceRange = 2;
        settings.SourceVoltageV = 100;
        Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), TimeSpan.FromMilliseconds(200));

        await writer.ApplyProfileAsync(settings);

        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(12, writer.WriteCount);
        Assert.DoesNotContain(Th2690Commands.SourceValue(100), instrument.SentCommands);
        Assert.DoesNotContain(Th2690Commands.SourceOff, instrument.SentCommands);
    }

    [Fact]
    public async Task SettingWriter_ByDuration_UsesContinuousMeasureMode()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        Th2690ProfileSettings settings = InsulationResistanceFakesProfiles.ValidProfile().Th2690;
        settings.SamplingMode = Th2690SamplingMode.ByDuration;
        Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), TimeSpan.FromMilliseconds(200));

        await writer.ApplyProfileAsync(settings);

        Assert.Contains(Th2690Commands.MeasureModeContinuous, instrument.SentCommands);
        Assert.DoesNotContain(Th2690Commands.MeasureModeSingle, instrument.SentCommands);
    }

    [Fact]
    public void ValidateProfile_ChecksSamplingAndCorrectionSettings()
    {
        Th2690InsulationEngine engine = new();
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        Assert.Empty(engine.ValidateProfile(profile));

        profile.Th2690.SamplingMode = (Th2690SamplingMode)99;
        profile.Th2690.SampleCount = 0;
        profile.Th2690.SamplingDurationSeconds = 0.5;
        profile.Th2690.SamplingIntervalSeconds = 0;
        profile.Th2690.Aggregation = (Th2690AggregationMode)99;
        profile.Channels[0].CorrectionK = double.NaN;
        profile.Channels[0].CorrectionB = double.PositiveInfinity;

        IReadOnlyList<SectionValidationError> errors = engine.ValidateProfile(profile);
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SamplingMode");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SampleCount");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SamplingDuration");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SamplingInterval");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690Aggregation");
        Assert.DoesNotContain(errors, error => error.Key == "RT_Err_Th2690CorrectionMode");
        Assert.Contains(InsulationResistanceSectionValidator.ValidateProfile(profile),
            error => error.Key == "RT_Err_Correction" && error.Member == "CH1");
    }

    private static InsulationResistanceSubStation Station() => new()
    {
        Name = "工位1",
        Enabled = true
    };
}

internal static class InsulationResistanceFakesProfiles
{
    public static InsulationResistanceProfileSection ValidProfile()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
        profile.Th2690.SampleCount = 1;
        profile.Channels[0].RangeText = "[1E6,1E12]";
        profile.Channels[0].LowerLimit = 1e6;
        profile.Channels[0].UpperLimit = 1e12;
        return profile;
    }
}
