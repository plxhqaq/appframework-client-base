using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class CapacitanceProfileSectionDefaultsTests
{
    [Fact]
    public void ParameterlessSection_HasUsableDefaults()
    {
        CapacitanceProfileSection section = new();

        Assert.Equal(CapacitanceDefinition.Instance.ModuleId, section.ModuleId);
        Assert.Equal(1, section.ChannelCount);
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
        Assert.Equal(fresh.ChannelCount, profile.ChannelCount);
        Assert.Equal(fresh.Channels.Count, profile.Channels.Count);
        Assert.Equal(fresh.Channels[0].RangeText, profile.Channels[0].RangeText);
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
}
