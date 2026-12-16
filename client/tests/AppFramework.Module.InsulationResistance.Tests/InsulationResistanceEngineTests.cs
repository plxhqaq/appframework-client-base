using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceEngineTests
{
    [Fact]
    public async Task Run_SkipsMatchingSettings_EnablesAutoReturn_AndJudgesRange()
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
        Assert.Equal(Th2690Commands.AutoReturnOn, Assert.Single(instrument.SentCommands));
        Assert.Equal(1, instrument.AutoReturnCalls);

        await engine.ReleaseAsync(instrument, profile, Station());
        Assert.Equal(1, instrument.SafetyStopCalls);
        Assert.Equal(Th2690Commands.AutoReturnOff, instrument.SentCommands[^1]);
    }

    [Fact]
    public async Task Run_AggregatesSamplesByCount()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnFrames.Clear();
        instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(1e9));
        instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(3e9));
        instrument.AutoReturnFrameDelay = TimeSpan.FromMilliseconds(1050);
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
    }

    [Fact]
    public async Task Run_AppliesCompensationBeforeSimpleCorrectionModes()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.Compensation = 10;
        profile.Channels[0].Compensation = 5;
        profile.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
        profile.Th2690.SampleCount = 1;

        (InsulationCorrectionMode Mode, double K, double B, double Expected)[] cases =
        [
            (InsulationCorrectionMode.None, 9, 9, 1e9 + 15),
            (InsulationCorrectionMode.Offset, 9, -15, 1e9),
            (InsulationCorrectionMode.Scale, 2, 9, 2 * (1e9 + 15)),
            (InsulationCorrectionMode.Linear, 2, 1, 2 * (1e9 + 15) + 1)
        ];
        foreach ((InsulationCorrectionMode mode, double k, double b, double expected) in cases)
        {
            FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
            await instrument.ConnectAsync();
            instrument.AutoReturnFrames.Clear();
            instrument.AutoReturnFrames.Add(InsulationResistanceFakes.Frame(1e9));
            profile.Th2690.CorrectionMode = mode;
            profile.Th2690.CorrectionK = k;
            profile.Th2690.CorrectionB = b;

            InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());

            Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
            Assert.Equal(1e9, Assert.Single(result.Readings).RawValue);
            Assert.Equal(expected, Assert.Single(result.Readings).Value!.Value, 6);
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
            (i => i.AutoReturnFrames.Clear(), "未采集到有效样本"),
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
    public async Task Run_AutoReturnException_ReturnsSafetyUnconfirmedFailure()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnException = new InvalidOperationException("模拟自动返回失败");
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();

        InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("模拟自动返回失败", result.Error);
    }

    [Fact]
    public async Task Run_SettingsConfirmationFailure_StopsBeforeEnergizing()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.QueryResponses[Th2690Commands.ResistanceSpeedQuery] = "FAST";
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();

        InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(instrument, profile, Station());

        Assert.Equal(InsulationResistanceOutcome.Ng, result.Outcome);
        Assert.True(result.SafetyConfirmed);
        Assert.Contains("RES:SPEED", result.Error);
        Assert.Equal(0, instrument.AutoReturnCalls);
        Assert.Equal(1, instrument.SafetyStopCalls);
        Assert.DoesNotContain(instrument.SentCommands, command => command.Contains("SRC ON"));
    }

    [Fact]
    public async Task SettingWriter_RetriesConfirmQueriesAndSucceedsOnThirdAttempt()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.QueryFailuresRemaining[Th2690Commands.ResistanceSpeedQuery] = 3;
        Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), TimeSpan.FromMilliseconds(200));

        await writer.ApplyProfileAsync(InsulationResistanceFakesProfiles.ValidProfile().Th2690);

        Assert.Contains(Th2690Commands.ResistanceSpeed("SLOW"), instrument.SentCommands);
        Assert.Equal(4, instrument.QueriedCommands.Count(c => c == Th2690Commands.ResistanceSpeedQuery));
    }

    [Fact]
    public async Task SettingWriter_ThrowsAfterThreeFailedConfirmQueries()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.QueryResponses[Th2690Commands.ResistanceSpeedQuery] = "FAST";
        Th2690SettingWriter writer = new(new InstrumentCommandAdapter(instrument), TimeSpan.FromMilliseconds(200));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            writer.ApplyProfileAsync(InsulationResistanceFakesProfiles.ValidProfile().Th2690));

        Assert.Contains("RES:SPEED", error.Message);
        Assert.Contains("已查询 3 次", error.Message);
        Assert.Equal(4, instrument.QueriedCommands.Count(c => c == Th2690Commands.ResistanceSpeedQuery));
        Assert.Contains(Th2690Commands.ResistanceSpeed("SLOW"), instrument.SentCommands);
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
        profile.Th2690.CorrectionMode = (InsulationCorrectionMode)99;
        profile.Th2690.CorrectionK = double.NaN;
        profile.Th2690.CorrectionB = double.PositiveInfinity;

        IReadOnlyList<SectionValidationError> errors = engine.ValidateProfile(profile);
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SamplingMode");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SampleCount");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SamplingDuration");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690SamplingInterval");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690Aggregation");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690CorrectionMode");
        Assert.Contains(errors, error => error.Key == "RT_Err_Th2690Correction");
    }

    private static InsulationResistanceSubStation Station() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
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
