namespace AppFramework.Module.RightWiperMotor.Models;

public enum RightWiperLoadSpeedAggregation
{
    Max,
    Min,
    Average,
}

public sealed class RightWiperNumericItemSetting
{
    public string TestName { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    public string RangeText { get; set; } = string.Empty;

    public double CoefficientK { get; set; } = 1.0;

    public double CoefficientB { get; set; }

    public bool IsValidRange => Data.Processing.Models.RangeCollection.Parse(RangeText) is { IsEmpty: false };

    public RightWiperNumericTestResult Judge(double? rawValue)
    {
        if (rawValue is null || !double.IsFinite(rawValue.Value))
        {
            return RightWiperNumericTestResult.Unfinished(TestName, Unit, RangeText);
        }

        double value = rawValue.Value * CoefficientK + CoefficientB;
        var ranges = Data.Processing.Models.RangeCollection.Parse(RangeText);
        bool isOk = !ranges.IsEmpty && ranges.IsInRange(value);
        return new RightWiperNumericTestResult(TestName, Unit, RangeText, rawValue, value, isOk);
    }
}

public sealed record RightWiperNumericTestResult(
    string TestName,
    string Unit,
    string RangeText,
    double? RawValue,
    double? Value,
    bool? IsOk)
{
    public static RightWiperNumericTestResult Unfinished(
        string testName,
        string unit,
        string rangeText) => new(testName, unit, rangeText, null, null, null);
}
