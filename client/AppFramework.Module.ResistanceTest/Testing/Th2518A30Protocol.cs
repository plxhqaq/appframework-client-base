using System.Globalization;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>ECG 复用的 TH2518A-30 命令；只负责仪表协议，不采用仪表比较器判定。</summary>
public static class Th2518A30Commands
{
    public const string Identity = "*IDN?";
    public const string Trigger = "TRIG";
    public const string DisplayPageMeasure = "DISP:PAGE MEAS";
    public const string ComparatorOn = "COMP:STAT ON";
    public const string ScanMode = "SYST:MEASMODE SCAN";
    public const string SequentialMode = "SYST:MEASMODE SEQ";
    public static string ComparatorMode(string mode) => $"COMP:MODE {mode.Trim().ToUpperInvariant()}";
    public static string ChannelState(int channelId, bool on) => $"CHAN{channelId}:STAT {(on ? "ON" : "OFF")}";
    public static string ChannelLimit(int channelId, string mode, bool upper, double value) =>
        $"CHAN{channelId}:RES:{mode.Trim().ToUpperInvariant()}:{(upper ? "UPP" : "LOW")} "
        + value.ToString("0.###", CultureInfo.InvariantCulture);
}

public readonly record struct Th2518A30Reading(int ChannelId, double RawValue, bool StatusOk);

public static class Th2518A30ResponseParser
{
    public static IReadOnlyDictionary<int, Th2518A30Reading> Parse(string? response)
    {
        Dictionary<int, Th2518A30Reading> readings = [];
        if (string.IsNullOrWhiteSpace(response)) return readings;
        foreach (string segment in response.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = segment.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 3 || !parts[0].StartsWith("CH", StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(parts[0][2..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int channelId)
                || channelId < 1
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value)) continue;
            readings[channelId] = new(channelId, value, string.Equals(parts[2], "+01", StringComparison.OrdinalIgnoreCase));
        }
        return readings;
    }
}
