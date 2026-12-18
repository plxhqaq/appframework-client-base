using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Testing;
using AppFramework.Module.Capacitance.UI.ViewModels;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class CapacitanceProfileSectionDefaultsTests
{
    [Fact]
    public void ParameterlessSection_HasUsableDefaults()
    {
        CapacitanceProfileSection section = new();

        Assert.Equal(CapacitanceDefinition.Instance.ModuleId, section.ModuleId);
        Assert.Equal("F", section.DisplayUnit);
        Assert.Equal(2, section.NgRetryCount);
        CapacitanceChannelConfig channel = Assert.Single(section.Channels);
        CapacitanceChannelConfig expected = CapacitanceDefinition.Channel(1, 1e-9, 1e-3, true);
        Assert.Equal(expected.ChannelId, channel.ChannelId);
        Assert.Equal(expected.Label, channel.Label);
        Assert.Equal(expected.RangeText, channel.RangeText);
        Assert.Equal(expected.LowerLimit, channel.LowerLimit);
        Assert.Equal(expected.UpperLimit, channel.UpperLimit);
        Assert.True(channel.Enabled);
    }

    [Fact]
    public void DefinitionCreateProfile_MatchesParameterlessDefaults()
    {
        CapacitanceProfileSection fresh = new();
        CapacitanceProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();

        Assert.Equal(fresh.ModuleId, profile.ModuleId);
        Assert.Equal(fresh.DisplayUnit, profile.DisplayUnit);
        Assert.Equal(fresh.Channels.Count, profile.Channels.Count);
        Assert.Equal(fresh.Channels[0].RangeText, profile.Channels[0].RangeText);
    }

    [Fact]
    public void ValidateProfile_RejectsNonSingleChannel_AndInvalidDisplayUnit()
    {
        CapacitanceProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.Channels.Add(CapacitanceDefinition.Channel(2, 1e-9, 1e-3, true));
        profile.DisplayUnit = "ohm";

        var errors = CapacitanceSectionValidator.ValidateProfile(profile);

        Assert.Contains(errors, e => e.Key == "RT_Err_ChannelCount");
        Assert.Contains(errors, e => e.Key == "RT_Err_DisplayUnit");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    public void ValidateProfile_InvalidNgRetryCount_IsRejected(int retryCount)
    {
        CapacitanceProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.NgRetryCount = retryCount;

        Assert.Contains(CapacitanceSectionValidator.ValidateProfile(profile),
            error => error.Key == "RT_Err_RetryCount" && error.Member == nameof(profile.NgRetryCount));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void ValidateProfile_NgRetryCountWithinRange_IsAccepted(int retryCount)
    {
        CapacitanceProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.NgRetryCount = retryCount;

        Assert.Empty(CapacitanceSectionValidator.ValidateProfile(profile));
    }

    [Fact]
    public void ProfileEditor_SamplingModeTogglesCountAndDurationFields()
    {
        using CapacitanceProfileSectionEditorViewModel editor = new();
        editor.Load(new CapacitanceProfileSection(), () => { });

        editor.SamplingMode = CapacitanceSamplingMode.ByDuration;
        Assert.False(editor.IsSamplingByCount);
        Assert.True(editor.IsSamplingByDuration);

        editor.SamplingMode = CapacitanceSamplingMode.ByCount;
        Assert.True(editor.IsSamplingByCount);
        Assert.False(editor.IsSamplingByDuration);
    }

    [Fact]
    public void ValidateProfile_ByDuration_IsAcceptedWithDefaultTimeout()
    {
        CapacitanceProfileSection profile = CapacitanceDefinition.Instance.CreateProfile();
        profile.SamplingMode = CapacitanceSamplingMode.ByDuration;
        profile.SamplingDurationSeconds = 30;

        Assert.Empty(new Uc2836BEngine().ValidateProfile(profile));
    }
}
