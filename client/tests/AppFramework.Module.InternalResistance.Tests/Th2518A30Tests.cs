using AppFramework.Module.InternalResistance.Instrument;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class Th2518A30Tests
{
    [Fact]
    public void Commands_UseReferenceSpelling()
    {
        Assert.Equal("TRIG", Th2518A30Commands.Trigger);
        Assert.Equal("*TRG", Th2518A30Commands.TriggerStar);
        Assert.Equal("TRIG:SOUR BUS", Th2518A30Commands.TriggerSourceBus);
        Assert.Equal("DISP:PAGE MEAS", Th2518A30Commands.DisplayPageMeasure);
        Assert.Equal("COMP:STAT ON", Th2518A30Commands.ComparatorOn);
        Assert.Equal("COMP:MODE ATOL", Th2518A30Commands.ComparatorMode("ATOL"));
        Assert.Equal("CHAN3:STAT OFF", Th2518A30Commands.ChannelState(3, false));
        Assert.Equal("CHAN1:RES:ATOL:UPP 10.5", Th2518A30Commands.ChannelLimit(1, "ATOL", true, 10.5));
        Assert.Equal("CHAN1:RES:ATOL:LOW -1.25", Th2518A30Commands.ChannelLimit(1, "ATOL", false, -1.25));
    }

    [Theory]
    [InlineData("atol", "ATOL")]
    [InlineData("Ptol", "PTOL")]
    [InlineData("abs", "ABS")]
    [InlineData(" ABS ", "ABS")]
    public void NormalizeMode_ValidModes_AreUppercased(string mode, string expected)
    {
        Assert.Equal($"COMP:MODE {expected}", Th2518A30Commands.ComparatorMode(mode));
        Assert.StartsWith($"CHAN1:RES:{expected}:UPP ", Th2518A30Commands.ChannelLimit(1, mode, true, 1.0));
    }

    [Theory]
    [InlineData("PT0L")]
    [InlineData("AT0L")]
    [InlineData("x")]
    public void NormalizeMode_Unknown_Throws(string mode)
    {
        Assert.Throws<ArgumentException>(() => Th2518A30Commands.ComparatorMode(mode));
        Assert.Throws<ArgumentException>(() => Th2518A30Commands.ChannelLimit(1, mode, true, 1.0));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NormalizeMode_NullOrWhitespace_Throws(string? mode)
    {
        Assert.Throws<ArgumentException>(() => Th2518A30Commands.ComparatorMode(mode));
        Assert.Throws<ArgumentException>(() => Th2518A30Commands.ChannelLimit(1, mode, false, 1.0));
    }

    [Fact]
    public void Parse_MapsChannelsValuesAndStatus()
    {
        IReadOnlyDictionary<int, Th2518A30Reading> readings =
            Th2518A30ResponseParser.Parse("CH01,10.5,+01;CH02,-2.25,+00;CH10,3.0,+01");

        Assert.Equal(3, readings.Count);
        Assert.Equal(10.5, readings[1].RawValue, 6);
        Assert.True(readings[1].StatusOk);
        Assert.False(readings[2].StatusOk);
        Assert.Equal(3.0, readings[10].RawValue, 6);
    }

    [Fact]
    public void Parse_SkipsMalformedSegments_AndAcceptsEmpty()
    {
        Assert.Empty(Th2518A30ResponseParser.Parse(string.Empty));
        Assert.Empty(Th2518A30ResponseParser.Parse("garbage;CHX,1,+01;CH2,abc,+01"));

        IReadOnlyDictionary<int, Th2518A30Reading> readings =
            Th2518A30ResponseParser.Parse(" ;CH7,1.5,+01; ");
        Assert.True(readings.ContainsKey(7));
    }

    [Fact]
    public void Parse_ComparatorOnFormat_UsesThreeFields()
    {
        IReadOnlyDictionary<int, Th2518A30Reading> readings =
            Th2518A30ResponseParser.Parse("+01,+9.90000E+37,+02;+02,+5.5,+01");

        Assert.Equal(2, readings.Count);
        Assert.Equal(9.9e37, readings[1].RawValue);
        Assert.False(readings[1].StatusOk);
        Assert.Equal(5.5, readings[2].RawValue);
        Assert.True(readings[2].StatusOk);
    }

    [Fact]
    public void Parse_ComparatorOffFormat_AcceptsTwoFields()
    {
        IReadOnlyDictionary<int, Th2518A30Reading> readings =
            Th2518A30ResponseParser.Parse("+01,+9.90000E+37;+02,+5.5");

        Assert.Equal(2, readings.Count);
        Assert.Equal(9.9e37, readings[1].RawValue);
        Assert.True(readings[1].StatusOk);
        Assert.Equal(5.5, readings[2].RawValue);
        Assert.True(readings[2].StatusOk);
    }

    [Fact]
    public void Parse_UsesInvariantCulture_ForDecimalPoint()
    {
        IReadOnlyDictionary<int, Th2518A30Reading> readings =
            Th2518A30ResponseParser.Parse("CH1,1234.567,+01");
        Assert.Equal(1234.567, readings[1].RawValue, 6);
    }
}
