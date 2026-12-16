using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceProfileSectionDefaultsTests
{
    [Fact]
    public void ParameterlessSection_HasUsableDefaults()
    {
        InsulationResistanceProfileSection section = new();

        Assert.Equal(InsulationResistanceDefinition.Instance.ModuleId, section.ModuleId);
        Assert.Equal(1, section.ChannelCount);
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
}
