using System.Globalization;
using System.Text.RegularExpressions;

namespace AppFramework.Module.ResistanceTest.Testing;

public static partial class LcrResponseParser
{
    [GeneratedRegex(@"([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)\s*([pPnNuUmMfF]?F)", RegexOptions.CultureInvariant)]
    private static partial Regex ValueWithUnit();

    public static bool TryParseFarads(string? response, out double farads, out string? error)
    {
        farads = 0;
        error = null;
        if (string.IsNullOrWhiteSpace(response))
        {
            error = "LCR 响应为空";
            return false;
        }
        Match match = ValueWithUnit().Match(response);
        if (!match.Success)
        {
            error = $"LCR 响应没有可识别的数值/电容单位：{response.Trim()}";
            return false;
        }
        if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value))
        {
            error = $"LCR 数值非法或非有限值：{response.Trim()}";
            return false;
        }
        double multiplier = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "pf" => 1e-12,
            "nf" => 1e-9,
            "uf" => 1e-6,
            "mf" => 1e-3,
            "f" => 1,
            _ => throw new InvalidOperationException("未处理的电容单位")
        };
        farads = value * multiplier;
        if (!double.IsFinite(farads))
        {
            error = "LCR 单位换算结果超出有限双精度范围";
            return false;
        }
        return true;
    }
}
