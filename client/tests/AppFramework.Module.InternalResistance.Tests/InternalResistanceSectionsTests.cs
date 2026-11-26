using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceSectionsTests
{
    [Fact]
    public void Profile_Defaults_AreSafeDisabledAndFailClosed()
    {
        InternalResistanceProfileSection profile = new();
        Assert.Equal("ABS", profile.ComparatorMode);
        Assert.Equal(5000, profile.TriggerTimeoutMs);
        Assert.Equal(16, profile.ChannelCount);
        Assert.Equal(Enumerable.Range(1, 16), profile.Channels.Select(c => c.ChannelId));
        Assert.All(profile.Channels, c => Assert.False(c.Enabled));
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
    public void Station_Defaults_HaveLeftAndRight_AndValidateAgainstDefaultProfile()
    {
        InternalResistanceStationSection station = new();
        Assert.Equal(2, station.SubStations.Count);
        Assert.Equal("左", station.SubStations[0].Name);
        Assert.Equal(300, station.SubStations[0].AddressStart);
        Assert.Equal(1, station.SubStations[0].FirstChannel);
        Assert.Equal("右", station.SubStations[1].Name);
        Assert.Equal(500, station.SubStations[1].AddressStart);
        Assert.Equal(9, station.SubStations[1].FirstChannel);

        Assert.Empty(InternalResistanceSectionValidator.ValidateStation(station, new InternalResistanceProfileSection()));
    }

    [Fact]
    public void Station_OverlappingChannelWindows_AreRejected()
    {
        InternalResistanceStationSection station = new();
        station.SubStations[1].FirstChannel = 8;

        Assert.Contains(InternalResistanceSectionValidator.ValidateStation(station, new InternalResistanceProfileSection()),
            e => e.Key == "IR_Err_ChannelOverlap");
    }

    [Fact]
    public void Station_OverlappingAddressBlocks_AreRejected()
    {
        InternalResistanceStationSection station = new();
        station.SubStations[1].AddressStart = 310;

        Assert.Contains(InternalResistanceSectionValidator.ValidateStation(station, new InternalResistanceProfileSection()),
            e => e.Key == "IR_Err_AddressOverlap");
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
    public void StationSection_JsonRoundTrip_KeepsSubStations()
    {
        InternalResistanceStationSection station = new();
        station.SubStations[0].Name = "左腔";

        InternalResistanceStationSection copy =
            InternalResistanceStationSectionSerializer.Parse(InternalResistanceStationSectionSerializer.Serialize(station));

        Assert.Equal("左腔", copy.SubStations[0].Name);
        Assert.Equal(500, copy.SubStations[1].AddressStart);
    }

    [Fact]
    public void StationSection_ParseInvalidJson_FallsBackToDefaults()
    {
        Assert.Equal(2, InternalResistanceStationSectionSerializer.Parse("{not-json").SubStations.Count);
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
    [InlineData(int.MaxValue)]
    public void Station_RawJsonRetryCountOutsideRange_FailsClosed(int retries)
    {
        InternalResistanceStationSection section = InternalResistanceStationSectionSerializer.Parse(
            $$"""{"NgRetryCount":{{retries}}}""");
        Assert.Contains(InternalResistanceSectionValidator.ValidateStation(section, new InternalResistanceProfileSection()),
            e => e.Key == "IR_Err_NgRetryCount");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65505)]
    [InlineData(int.MaxValue)]
    public void Station_AddressBlockOutsidePlcRange_IsRejected(int address)
    {
        InternalResistanceStationSection station = new();
        station.SubStations[0].AddressStart = address;
        Assert.Contains(InternalResistanceSectionValidator.ValidateStation(station, new InternalResistanceProfileSection()),
            e => e.Key == "IR_Err_AddressRange");
    }

    [Fact]
    public void Station_ChannelWindowBeyond16_IsRejected()
    {
        InternalResistanceStationSection station = new();
        station.SubStations[0].ChannelCount = 17;
        Assert.Contains(InternalResistanceSectionValidator.ValidateStation(station, new InternalResistanceProfileSection()),
            e => e.Key == "IR_Err_StationChannelRange");
    }
}
