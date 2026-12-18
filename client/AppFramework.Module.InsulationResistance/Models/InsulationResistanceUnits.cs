using System.Globalization;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>绝缘电阻显示单位（仪表返回 Ω，按档案显示单位换算后展示/计算/保存/上传）。</summary>
public static class InsulationResistanceUnits
{
    public const string Default = "Ω";

    public static IReadOnlyList<string> Units { get; } = [Default, "kΩ", "MΩ", "GΩ", "TΩ"];

    public static bool IsValid(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
        {
            return false;
        }

        return Units.Contains(unit.Trim(), StringComparer.Ordinal);
    }

    public static string Normalize(string? unit) => IsValid(unit) ? unit!.Trim() : Default;

    /// <summary>1 显示单位等于多少 Ω。</summary>
    public static double FactorToBase(string? unit) => Normalize(unit) switch
    {
        "kΩ" => 1e3,
        "MΩ" => 1e6,
        "GΩ" => 1e9,
        "TΩ" => 1e12,
        _ => 1
    };

    public static double ConvertFromBase(double baseValue, string? unit) => baseValue / FactorToBase(unit);

    public static double ConvertToBase(double value, string? unit) => value * FactorToBase(unit);

    public static string ConvertRangeText(string? rangeText, string? fromUnit, string? toUnit)
    {
        string text = rangeText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)
            || string.Equals(Normalize(fromUnit), Normalize(toUnit), StringComparison.Ordinal))
        {
            return text;
        }

        RangeCollection range = RangeCollection.Parse(text);
        if (range.IsEmpty)
        {
            return text;
        }

        double ratio = FactorToBase(fromUnit) / FactorToBase(toUnit);
        return string.Join(";", range.Segments.Select(segment =>
            $"{(segment.LowInclusive ? '[' : '(')}{FormatBound(segment.Low * ratio)},{FormatBound(segment.High * ratio)}{(segment.HighInclusive ? ']' : ')')}"));
    }

    private static string FormatBound(double value) => value.ToString("G15", CultureInfo.InvariantCulture);
}
