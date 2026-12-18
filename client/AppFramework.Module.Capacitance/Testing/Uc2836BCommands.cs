using System.Globalization;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

/// <summary>LCR SCPI 指令集中文手册（§1.1.2~1.1.13）的命令集中定义，禁止页面或引擎散落硬编码。</summary>
public static class Uc2836BCommands
{
    public const string IdentityQuery = "*IDN?";
    public const string Abort = "ABOR";
    public const string FrequencyQuery = "FREQ?";
    public const string AcVoltageQuery = "VOLT?";
    public const string FunctionQuery = "FUNC:IMP?";
    public const string RangeAutoQuery = "FUNC:IMP:RANG:AUTO?";
    public const string RangeQuery = "FUNC:IMP:RANG?";
    public const string ApertureQuery = "APER?";
    public const string TriggerSourceQuery = "TRIG:SOUR?";
    public const string Trigger = "TRIG";
    public const string FetchQuery = "FETC?";
    public const string CorrectionOpenQuery = "CORR:OPEN:STAT?";
    public const string CorrectionShortQuery = "CORR:SHOR:STAT?";
    public const string CorrectionOpen = "CORR:OPEN";
    public const string CorrectionShort = "CORR:SHOR";

    public static readonly IReadOnlyList<double> ManualRangesOhm =
        [10, 30, 100, 300, 1000, 3000, 10000, 30000, 100000];

    public static string Frequency(double hz) =>
        $"FREQ {hz.ToString("G9", CultureInfo.InvariantCulture)}";

    public static string AcVoltage(double volts) =>
        $"VOLT {volts.ToString("G9", CultureInfo.InvariantCulture)}";

    public static string Function(string code) =>
        $"FUNC:IMP {Uc2836BMeasurementFunctions.Normalize(code)}";

    public static string RangeAuto(bool auto) =>
        $"FUNC:IMP:RANG:AUTO {(auto ? "ON" : "OFF")}";

    public static string Range(double ohm) =>
        $"FUNC:IMP:RANG {ohm.ToString("0.#####", CultureInfo.InvariantCulture)}OHM";

    public static string Aperture(Uc2836BAperture aperture) => aperture switch
    {
        Uc2836BAperture.Fast => "APER FAST",
        Uc2836BAperture.Medium => "APER MED",
        Uc2836BAperture.Slow => "APER SLOW",
        _ => throw new ArgumentOutOfRangeException(nameof(aperture))
    };

    public static string ApertureToken(Uc2836BAperture aperture) => aperture switch
    {
        Uc2836BAperture.Fast => "FAST",
        Uc2836BAperture.Medium => "MED",
        Uc2836BAperture.Slow => "SLOW",
        _ => throw new ArgumentOutOfRangeException(nameof(aperture))
    };

    public static string TriggerSource(Uc2836BTriggerSource source) => $"TRIG:SOUR {TriggerSourceToken(source)}";

    public static string TriggerSourceToken(Uc2836BTriggerSource source) => source switch
    {
        Uc2836BTriggerSource.Internal => "INT",
        Uc2836BTriggerSource.External => "EXT",
        Uc2836BTriggerSource.Bus => "BUS",
        Uc2836BTriggerSource.Hold => "HOLD",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    public static bool IsValidManualRange(double ohm) =>
        double.IsFinite(ohm) && ManualRangesOhm.Any(range => Math.Abs(range - ohm) <= 1e-9);
}

public sealed record Uc2836BMeasurementFunctionInfo(string Code, string LabelKey, string Unit);

/// <summary>FUNC:IMP 功能码与主参数单位映射；Data A 按功能对应到档案单位。</summary>
public static class Uc2836BMeasurementFunctions
{
    private static readonly IReadOnlyList<Uc2836BMeasurementFunctionInfo> All =
    [
        new("CPD", "RT_LcrFunc_CPD", "F"),
        new("CPQ", "RT_LcrFunc_CPQ", "F"),
        new("CPG", "RT_LcrFunc_CPG", "F"),
        new("CPRP", "RT_LcrFunc_CPRP", "F"),
        new("CSD", "RT_LcrFunc_CSD", "F"),
        new("CSQ", "RT_LcrFunc_CSQ", "F"),
        new("CSRS", "RT_LcrFunc_CSRS", "F"),
        new("LPQ", "RT_LcrFunc_LPQ", "H"),
        new("LPD", "RT_LcrFunc_LPD", "H"),
        new("LPG", "RT_LcrFunc_LPG", "H"),
        new("LPRP", "RT_LcrFunc_LPRP", "H"),
        new("LSD", "RT_LcrFunc_LSD", "H"),
        new("LSQ", "RT_LcrFunc_LSQ", "H"),
        new("LSRS", "RT_LcrFunc_LSRS", "H"),
        new("LSDCR", "RT_LcrFunc_LSDCR", "H"),
        new("RX", "RT_LcrFunc_RX", "Ω"),
        new("ZTD", "RT_LcrFunc_ZTD", "Ω"),
        new("ZTR", "RT_LcrFunc_ZTR", "Ω"),
        new("GB", "RT_LcrFunc_GB", "S"),
        new("YTD", "RT_LcrFunc_YTD", "S"),
        new("YTR", "RT_LcrFunc_YTR", "S"),
        new("DCR", "RT_LcrFunc_DCR", "Ω")
    ];

    public static IReadOnlyList<Uc2836BMeasurementFunctionInfo> Items => All;

    public static string Normalize(string? code)
    {
        string normalized = (code ?? string.Empty).Trim().Replace(" ", string.Empty).ToUpperInvariant();
        return normalized switch
        {
            "CP" => "CPD",
            "CS" => "CSD",
            "LP" => "LPD",
            "LS" => "LSD",
            "Z" => "ZTD",
            "Y" => "YTD",
            "G" => "GB",
            "D" or "Q" => "CPD",
            _ => normalized
        };
    }

    public static bool IsSupported(string? code) =>
        All.Any(item => string.Equals(item.Code, Normalize(code), StringComparison.Ordinal));

    public static Uc2836BMeasurementFunctionInfo Get(string? code)
    {
        string normalized = Normalize(code);
        return All.FirstOrDefault(item => string.Equals(item.Code, normalized, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"不支持的 LCR 功能码：{code}");
    }

    public static string UnitSymbol(string? code) => IsSupported(code) ? Get(code).Unit : "F";
}
