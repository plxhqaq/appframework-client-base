using AppFramework.Module.InsulationResistance.Testing;

namespace AppFramework.Module.InsulationResistance.Tests;

/// <summary>
/// TH2690 <c>FETCH:ALL_S?</c> 解析器护栏。手册只给字段顺序、未给回包样例，
/// 因此这里锁死「拿不到 10 段或数值非法一律失败」的 fail-closed 语义。
/// </summary>
public sealed class Th2690MeasurementParserTests
{
    private const string ValidResponse =
        "3.06E+00,1.99E-05,0.00E+00,1.00E+06,2026/12/07 13:57:03,2.00E+01,--.--,2.43E+01,2.64E-01,0";

    [Fact]
    public void Parses_TenCommaSeparatedFields()
    {
        Assert.True(Th2690MeasurementParser.TryParse(ValidResponse, out Th2690MeasurementReading reading, out string? error));
        Assert.Null(error);
        Assert.True(reading.HasValue);
        Assert.Equal(1.00E+06, reading.ResistanceOhms);
        Assert.Equal(0, reading.ErrorCode);
        Assert.Equal(ValidResponse, reading.Raw);
    }

    [Fact]
    public void Parses_NonZeroErrorCode()
    {
        const string response =
            "3.06E+00,1.99E-05,0.00E+00,1.00E+06,2026/12/07 13:57:03,2.00E+01,--.--,2.43E+01,2.64E-01,6";
        Assert.True(Th2690MeasurementParser.TryParse(response, out Th2690MeasurementReading reading, out _));
        Assert.Equal(6, reading.ErrorCode);
    }

    [Theory]
    [InlineData("--.--")]
    [InlineData("OVERFLOW")]
    [InlineData("OVER")]
    [InlineData("INF")]
    [InlineData("NaN")]
    public void Treats_InvalidMarkersAsNoValue(string marker)
    {
        string response =
            $"3.06E+00,1.99E-05,0.00E+00,{marker},2026/12/07 13:57:03,2.00E+01,--.--,2.43E+01,2.64E-01,0";
        Assert.True(Th2690MeasurementParser.TryParse(response, out Th2690MeasurementReading reading, out _));
        Assert.False(reading.HasValue);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1,2,3")]
    [InlineData("3.06E+00,1.99E-05,0.00E+00,1.00E+06,2026/12/07 13:57:03,2.00E+01,--.--,2.43E+01,2.64E-01")]
    public void Rejects_MissingOrShortResponses(string response)
    {
        Assert.False(Th2690MeasurementParser.TryParse(response, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Rejects_NonNumericErrorCode()
    {
        const string response =
            "3.06E+00,1.99E-05,0.00E+00,1.00E+06,2026/12/07 13:57:03,2.00E+01,--.--,2.43E+01,2.64E-01,ERR";
        Assert.False(Th2690MeasurementParser.TryParse(response, out _, out string? error));
        Assert.Contains("错误码", error);
    }

    [Fact]
    public void Rejects_NonNumericResistance()
    {
        const string response =
            "3.06E+00,1.99E-05,0.00E+00,ABC,2026/12/07 13:57:03,2.00E+01,--.--,2.43E+01,2.64E-01,0";
        Assert.False(Th2690MeasurementParser.TryParse(response, out _, out string? error));
        Assert.Contains("电阻字段", error);
    }
}
