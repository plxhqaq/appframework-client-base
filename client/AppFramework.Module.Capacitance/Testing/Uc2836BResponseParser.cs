using System.Globalization;
using System.Text.RegularExpressions;

namespace AppFramework.Module.Capacitance.Testing;

public sealed record Uc2836BFetchResult(double PrimaryValue, double SecondaryValue, int StatusCode);

/// <summary>
/// LCR FETCh? 响应解析（手册 §1.1.13）：ASCII 「DATA A,DATA B,状态」。
/// DATA A/B 为 12 位科学计数法并可带单位；状态 0 为正常，-1 无数据、+1~+4 为异常。
/// </summary>
public static partial class Uc2836BResponseParser
{
    [GeneratedRegex(@"^\s*([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)\s*([A-Za-zµμΩ]*)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Quantity();

    public static bool TryParseFetch(string? response, string? functionCode, out Uc2836BFetchResult? result, out string? error)
    {
        result = null;
        error = null;
        if (string.IsNullOrWhiteSpace(response))
        {
            error = "LCR 响应为空";
            return false;
        }
        string trimmed = response.Trim().Trim('\r', '\n', '\0').Trim();
        string[] fields = trimmed.Split(',');
        if (fields.Length < 3)
        {
            error = $"LCR 响应字段不足（需 DATA A,DATA B,状态）：{trimmed}";
            return false;
        }
        if (!int.TryParse(fields[2].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int status))
        {
            error = $"LCR 响应状态码非法：{fields[2].Trim()}";
            return false;
        }
        if (status != 0)
        {
            error = $"LCR 测量状态异常（状态码 {status}）：{DescribeStatus(status)}";
            return false;
        }

        string expectedUnit = Uc2836BMeasurementFunctions.UnitSymbol(functionCode);
        if (!TryParseQuantity(fields[0], out double primary, out string? unit, out string? parseError))
        {
            error = $"LCR DATA A 非法：{parseError}";
            return false;
        }
        if (unit is not null && !string.Equals(unit, expectedUnit, StringComparison.Ordinal))
        {
            error = $"LCR DATA A 单位不匹配（功能 {functionCode} 期望 {expectedUnit}，收到 {unit}）：{trimmed}";
            return false;
        }
        if (!TryParseQuantity(fields[1], out double secondary, out _, out string? secondaryError))
        {
            error = $"LCR DATA B 非法：{secondaryError}";
            return false;
        }
        result = new Uc2836BFetchResult(primary, secondary, status);
        return true;
    }

    /// <summary>解析带可选单位/倍率的数值（供设置确认与响应解析共用），返回换算到基准单位后的值。</summary>
    public static bool TryParseQuantity(string? text, out double value, out string? dimension, out string? error)
    {
        value = 0;
        dimension = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "数值为空";
            return false;
        }
        Match match = Quantity().Match(text.Trim());
        if (!match.Success)
        {
            error = $"无法识别数值：{text.Trim()}";
            return false;
        }
        if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            || !double.IsFinite(number))
        {
            error = $"数值非法或非有限值：{text.Trim()}";
            return false;
        }
        string suffix = match.Groups[2].Value;
        if (suffix.Length == 0)
        {
            value = number;
            return true;
        }
        if (!TryResolveUnit(suffix, out dimension, out double multiplier))
        {
            error = $"未知单位：{suffix}";
            return false;
        }
        value = number * multiplier;
        if (!double.IsFinite(value))
        {
            error = $"单位换算结果超出有限双精度范围：{text.Trim()}";
            return false;
        }
        return true;
    }

    public static bool TryParseFarads(string? response, out double farads, out string? error)
    {
        farads = 0;
        error = null;
        if (!TryParseQuantity(response, out double value, out string? dimension, out error)) return false;
        if (dimension is not null && dimension != "F")
        {
            error = $"单位不是电容：{response?.Trim()}";
            return false;
        }
        farads = value;
        return true;
    }

    public static string DescribeStatus(int status) => status switch
    {
        -1 => "数据缓冲存储器中无数据",
        1 => "模拟电桥不平衡",
        2 => "A/D 转换不工作",
        3 => "信号源过载",
        4 => "恒压不可调",
        _ => $"未知异常状态码 {status}"
    };

    private static bool TryResolveUnit(string suffix, out string? dimension, out double multiplier)
    {
        dimension = null;
        multiplier = 1;
        string raw = suffix.Replace('µ', 'u').Replace('μ', 'u');
        string lower = raw.ToLowerInvariant();
        if (raw == "Ω") lower = "ohm";
        if (raw == "kΩ") lower = "kohm";
        switch (lower)
        {
            case "f": dimension = "F"; multiplier = 1; return true;
            case "pf": dimension = "F"; multiplier = 1e-12; return true;
            case "nf": dimension = "F"; multiplier = 1e-9; return true;
            case "uf": dimension = "F"; multiplier = 1e-6; return true;
            case "mf": dimension = "F"; multiplier = 1e-3; return true;
            case "h": dimension = "H"; multiplier = 1; return true;
            case "ph": dimension = "H"; multiplier = 1e-12; return true;
            case "nh": dimension = "H"; multiplier = 1e-9; return true;
            case "uh": dimension = "H"; multiplier = 1e-6; return true;
            case "mh": dimension = "H"; multiplier = 1e-3; return true;
            case "ohm": dimension = "OHM"; multiplier = 1; return true;
            case "kohm": dimension = "OHM"; multiplier = 1e3; return true;
            case "mohm": dimension = "OHM"; multiplier = raw == "MOHM" ? 1e6 : 1e6; return true;
            case "gohm": dimension = "OHM"; multiplier = 1e9; return true;
            case "s": dimension = "S"; multiplier = 1; return true;
            case "ms": dimension = "S"; multiplier = 1e-3; return true;
            case "us": dimension = "S"; multiplier = 1e-6; return true;
            case "ns": dimension = "S"; multiplier = 1e-9; return true;
            case "ps": dimension = "S"; multiplier = 1e-12; return true;
            case "hz": dimension = "HZ"; multiplier = 1; return true;
            case "khz": dimension = "HZ"; multiplier = 1e3; return true;
            case "mhz": dimension = "HZ"; multiplier = 1e6; return true;
            case "v": dimension = "V"; multiplier = 1; return true;
            case "mv": dimension = "V"; multiplier = 1e-3; return true;
            default: return false;
        }
    }
}
