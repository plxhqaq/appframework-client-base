using System.Globalization;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Module.InternalResistance.Models;

/// <summary>ECG 内阻显示单位（仪表返回 Ω，按档案显示单位换算后展示/计算/保存/上传）。</summary>
public static class InternalResistanceUnits
{
    public const string Default = "Ω";

    public static IReadOnlyList<string> Units { get; } = [Default, "mΩ", "kΩ", "MΩ"];

    public static bool IsValid(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
        {
            return false;
        }

        string trimmed = unit.Trim();
        return Units.Contains(trimmed, StringComparer.Ordinal);
    }

    public static string Normalize(string? unit) => IsValid(unit) ? unit!.Trim() : Default;

    /// <summary>1 显示单位等于多少 Ω。</summary>
    public static double FactorToBase(string? unit) => Normalize(unit) switch
    {
        "mΩ" => 1e-3,
        "kΩ" => 1e3,
        "MΩ" => 1e6,
        _ => 1
    };

    public static double ConvertFromBase(double baseValue, string? unit) => baseValue / FactorToBase(unit);

    public static double ConvertToBase(double value, string? unit) => value * FactorToBase(unit);

    /// <summary>
    /// 把范围串从 <paramref name="fromUnit"/> 换算到 <paramref name="toUnit"/>；
    /// 空/无法解析时原样返回，段边界与开闭区间保持不变。
    /// </summary>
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
