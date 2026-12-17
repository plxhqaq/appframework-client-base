using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceSectionsTests
{
    [Fact]
    public void Profile_Defaults_EnableAllChannelsWithSafeLimits()
    {
        InternalResistanceProfileSection profile = new();
        Assert.Equal("ABS", profile.ComparatorMode);
        Assert.Equal(15000, profile.TriggerTimeoutMs);
        Assert.Equal(2, profile.NgRetryCount);
        Assert.Equal(16, profile.ChannelCount);
        Assert.Equal(Enumerable.Range(1, 16), profile.Channels.Select(c => c.ChannelId));
        Assert.All(profile.Channels, c => Assert.True(c.Enabled));
        Assert.Empty(InternalResistanceSectionValidator.ValidateProfile(profile));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    [InlineData(64)]
    public void Profile_ChannelCountOutsidePhysicalRange_IsRejected(int count)
    {
        InternalResistanceProfileSection profile = new() { ChannelCount = count };
        Assert.Contains(InternalResistanceSectionValidator.ValidateProfile(profile), e => e.Key == "IR_Err_ProfileChannelCount");
    }

    [Theory]
    [InlineData("atolx")]
    [InlineData("")]
    public void Profile_InvalidComparatorMode_IsRejected(string mode)
    {
        InternalResistanceProfileSection profile = new() { ComparatorMode = mode };
        Assert.Contains(InternalResistanceSectionValidator.ValidateProfile(profile), e => e.Key == "IR_Err_ComparatorMode");
    }

    [Fact]
    public void Profile_EnabledChannelWithoutLimits_IsRejected()
    {
        InternalResistanceProfileSection profile = new();
        profile.Channels[0].Enabled = true;
        profile.Channels[0].RangeText = string.Empty;
        profile.Channels[0].LowerLimit = null;
        profile.Channels[0].UpperLimit = null;

        IReadOnlyList<SectionValidationError> errors = InternalResistanceSectionValidator.ValidateProfile(profile);

        Assert.Contains(errors, e => e.Key == "IR_Err_ChannelLimits" && e.Member == "CH1");
    }

    [Fact]
    public void Profile_DuplicateChannelIds_AreRejected()
    {
        InternalResistanceProfileSection profile = new();
        profile.Channels[1].ChannelId = 1;

        Assert.Contains(InternalResistanceSectionValidator.ValidateProfile(profile),
            e => e.Key == "IR_Err_ChannelDuplicate");
    }

    [Fact]
    public void Station_Defaults_HaveSingleSubStation_AndValidateAgainstDefaultProfile()
    {
        InternalResistanceStationSection station = new();
        InternalResistanceSubStation subStation = Assert.Single(station.SubStations);
        Assert.Equal("工位1", subStation.Name);
        Assert.Equal(19, station.BarcodeLength);

        Assert.Empty(InternalResistanceSectionValidator.ValidateStation(station, new InternalResistanceProfileSection()));
    }

    [Fact]
    public void Station_NoEnabledSubStation_IsRejected()
    {
        InternalResistanceStationSection station = new();
        foreach (InternalResistanceSubStation sub in station.SubStations) sub.Enabled = false;

        Assert.Contains(InternalResistanceSectionValidator.ValidateStation(station, new InternalResistanceProfileSection()),
            e => e.Key == "IR_Err_NoEnabledSubStation");
    }

    [Fact]
    public void StationSection_JsonRoundTrip_KeepsSubStationName()
    {
        InternalResistanceStationSection station = new();
        station.SubStations[0].Name = "工位A";

        InternalResistanceStationSection copy =
            InternalResistanceStationSectionSerializer.Parse(InternalResistanceStationSectionSerializer.Serialize(station));

        Assert.Equal("工位A", Assert.Single(copy.SubStations).Name);
    }

    [Fact]
    public void StationSection_ParseInvalidJson_FallsBackToDefaults()
    {
        Assert.Single(InternalResistanceStationSectionSerializer.Parse("{not-json").SubStations);
    }

    [Fact]
    public void Profile_ChannelListCountMismatch_IsRejected()
    {
        InternalResistanceProfileSection profile = new();
        profile.Channels.RemoveAt(15);

        Assert.Contains(InternalResistanceSectionValidator.ValidateProfile(profile),
            e => e.Key == "IR_Err_ChannelCountMismatch");
    }

    [Fact]
    public void Profile_ReducedChannelCount_WithNoEnabledChannels_IsValid()
    {
        InternalResistanceProfileSection profile = new();
        profile.ChannelCount = 8;
        profile.Channels.RemoveRange(8, 8);

        Assert.Empty(InternalResistanceSectionValidator.ValidateProfile(profile));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(64)]
    public void Station_RawJsonBarcodeLengthOutsideRange_FailsClosed(int length)
    {
        InternalResistanceStationSection section = InternalResistanceStationSectionSerializer.Parse(
            $$"""{"BarcodeLength":{{length}}}""");
        Assert.Contains(InternalResistanceSectionValidator.ValidateStation(section, new InternalResistanceProfileSection()),
            e => e.Key == "IR_Err_BarcodeLength");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    public void Profile_InvalidNgRetryCount_IsRejected(int retryCount)
    {
        InternalResistanceProfileSection profile = new() { NgRetryCount = retryCount };

        Assert.Contains(InternalResistanceSectionValidator.ValidateProfile(profile),
            e => e.Key == "IR_Err_NgRetryCount" && e.Member == nameof(profile.NgRetryCount));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void Profile_NgRetryCountWithinRange_IsAccepted(int retryCount)
    {
        InternalResistanceProfileSection profile = new() { NgRetryCount = retryCount };

        Assert.Empty(InternalResistanceSectionValidator.ValidateProfile(profile));
    }


}
