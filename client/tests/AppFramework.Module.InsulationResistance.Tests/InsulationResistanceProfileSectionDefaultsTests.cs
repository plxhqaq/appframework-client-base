using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.UI.ViewModels;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceProfileSectionDefaultsTests
{
    [Fact]
    public void ParameterlessSection_HasUsableDefaults()
    {
        InsulationResistanceProfileSection section = new();

        Assert.Equal(InsulationResistanceDefinition.Instance.ModuleId, section.ModuleId);
        Assert.Equal(1, section.ChannelCount);
        Assert.Equal(2, section.NgRetryCount);
        InsulationResistanceChannelConfig channel = Assert.Single(section.Channels);
        InsulationResistanceChannelConfig expected =
            InsulationResistanceDefinition.Channel(1, 1_000_000, 1_000_000_000_000, true);
        Assert.Equal(expected.ChannelId, channel.ChannelId);
        Assert.Equal(expected.Label, channel.Label);
        Assert.Equal(expected.RangeText, channel.RangeText);
        Assert.Equal(expected.LowerLimit, channel.LowerLimit);
        Assert.Equal(expected.UpperLimit, channel.UpperLimit);
        Assert.True(channel.Enabled);
        Assert.NotNull(section.Th2690);
        Assert.Equal(5, section.Th2690.SourceVoltageV);
    }

    [Fact]
    public void DefinitionCreateProfile_MatchesParameterlessDefaults()
    {
        InsulationResistanceProfileSection fresh = new();
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();

        Assert.Equal(fresh.ModuleId, profile.ModuleId);
        Assert.Equal(fresh.ChannelCount, profile.ChannelCount);
        Assert.Equal(fresh.Channels.Count, profile.Channels.Count);
        Assert.Equal(fresh.Channels[0].RangeText, profile.Channels[0].RangeText);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    public void ValidateProfile_InvalidNgRetryCount_IsRejected(int retryCount)
    {
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.NgRetryCount = retryCount;

        Assert.Contains(InsulationResistanceSectionValidator.ValidateProfile(profile),
            error => error.Key == "RT_Err_RetryCount" && error.Member == nameof(profile.NgRetryCount));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void ValidateProfile_NgRetryCountWithinRange_IsAccepted(int retryCount)
    {
        InsulationResistanceProfileSection profile = InsulationResistanceDefinition.Instance.CreateProfile();
        profile.NgRetryCount = retryCount;

        Assert.Empty(InsulationResistanceSectionValidator.ValidateProfile(profile));
    }

    [Fact]
    public void ProfileEditor_NgRetryCount_WritesBackAndClamps()
    {
        using InsulationResistanceProfileSectionEditorViewModel editor = new();
        int changed = 0;
        editor.Load(new InsulationResistanceProfileSection(), () => changed++);

        editor.NgRetryCount = 4;

        Assert.Equal(4, ((InsulationResistanceProfileSection)editor.Section!).NgRetryCount);
        Assert.Equal(1, changed);
        editor.NgRetryCount = 99;
        Assert.Equal(10, editor.NgRetryCount);
        editor.NgRetryCount = -1;
        Assert.Equal(0, editor.NgRetryCount);
    }

    [Fact]
    public void ProfileEditor_SamplingModeTogglesCountAndDurationFields()
    {
        using InsulationResistanceProfileSectionEditorViewModel editor = new();
        editor.Load(new InsulationResistanceProfileSection(), () => { });

        editor.Th2690SamplingMode = Th2690SamplingMode.ByDuration;
        Assert.False(editor.IsTh2690SamplingByCount);
        Assert.True(editor.IsTh2690SamplingByDuration);

        editor.Th2690SamplingMode = Th2690SamplingMode.ByCount;
        Assert.True(editor.IsTh2690SamplingByCount);
        Assert.False(editor.IsTh2690SamplingByDuration);
    }
}
