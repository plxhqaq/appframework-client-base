using Ecg = AppFramework.Module.ResistanceTest.Testing.Th2518A30Commands;
using EcgParser = AppFramework.Module.ResistanceTest.Testing.Th2518A30ResponseParser;
using Ir = AppFramework.Module.InternalResistance.Instrument.Th2518A30Commands;
using IrParser = AppFramework.Module.InternalResistance.Instrument.Th2518A30ResponseParser;

namespace AppFramework.Module.ResistanceTest.Tests;

/// <summary>
/// ECG 与内阻各持一份 TH2518A-30 命令表/解析器（模块隔离的刻意重复）。
/// 本护栏保证两份不会漂移：现场改命令拼写或解析规则时，必须同步改两处。
/// </summary>
public sealed class Th2518A30CommandParityTests
{
    [Fact]
    public void ConstantCommands_MatchInternalResistance()
    {
        Assert.Equal(Ir.Identity, Ecg.Identity);
        Assert.Equal(Ir.Trigger, Ecg.Trigger);
        Assert.Equal(Ir.DisplayPageMeasure, Ecg.DisplayPageMeasure);
        Assert.Equal(Ir.DisplayPageQuery, Ecg.DisplayPageQuery);
        Assert.Equal(Ir.ComparatorOn, Ecg.ComparatorOn);
        Assert.Equal(Ir.ComparatorStateQuery, Ecg.ComparatorStateQuery);
        Assert.Equal(Ir.ScanMode, Ecg.ScanMode);
        Assert.Equal(Ir.SequentialMode, Ecg.SequentialMode);
        Assert.Equal(Ir.MeasureModeQuery, Ecg.MeasureModeQuery);
    }

    [Theory]
    [InlineData("ATOL")]
    [InlineData("PTOL")]
    [InlineData("ABS")]
    [InlineData(" abs ")]
    public void ComparatorMode_MatchesInternalResistance(string mode)
        => Assert.Equal(Ir.ComparatorMode(mode), Ecg.ComparatorMode(mode));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("PERCENT")]
    public void ComparatorMode_RejectsSameInvalidModes(string mode)
    {
        Assert.Throws<ArgumentException>(() => Ir.ComparatorMode(mode));
        Assert.Throws<ArgumentException>(() => Ecg.ComparatorMode(mode));
    }

    [Theory]
    [InlineData(1, "ABS", true, 1000)]
    [InlineData(16, "PTOL", false, 0.0125)]
    [InlineData(3, " atol ", true, -1.5)]
    public void ChannelLimit_MatchesInternalResistance(int channelId, string mode, bool upper, double value)
        => Assert.Equal(Ir.ChannelLimit(channelId, mode, upper, value), Ecg.ChannelLimit(channelId, mode, upper, value));

    [Theory]
    [InlineData(1, true)]
    [InlineData(16, false)]
    public void ChannelState_MatchesInternalResistance(int channelId, bool on)
        => Assert.Equal(Ir.ChannelState(channelId, on), Ecg.ChannelState(channelId, on));

    [Theory]
    [InlineData("CH1,1.23,+01;CH2,4.56,+02")]
    [InlineData("")]
    [InlineData("CH1,NaN,+01")]
    [InlineData("CH1,Infinity,+01")]
    [InlineData("CH1,1.23")]
    [InlineData("XX1,1.23,+01")]
    [InlineData("CH0,1.23,+01")]
    public void ResponseParser_MatchesInternalResistance(string response)
    {
        IReadOnlyDictionary<int, AppFramework.Module.InternalResistance.Instrument.Th2518A30Reading> expected =
            IrParser.Parse(response);
        IReadOnlyDictionary<int, Testing.Th2518A30Reading> actual = EcgParser.Parse(response);

        Assert.Equal(expected.Count, actual.Count);
        foreach ((int channelId, var reading) in expected)
        {
            Assert.True(actual.TryGetValue(channelId, out Testing.Th2518A30Reading actualReading));
            Assert.Equal(reading.RawValue, actualReading.RawValue);
            Assert.Equal(reading.StatusOk, actualReading.StatusOk);
        }
    }
}
