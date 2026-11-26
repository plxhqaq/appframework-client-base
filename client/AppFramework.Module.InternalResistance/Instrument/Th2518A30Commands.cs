using System.Globalization;

namespace AppFramework.Module.InternalResistance.Instrument;

/// <summary>TH2518A-30 SCPI 命令文本（现场改拼写只动本表）。</summary>
/// <remarks>比较器模式非法值一律 <see cref="ArgumentException"/>，绝不静默回落 <c>ATOL</c>。</remarks>
public static class Th2518A30Commands
{
    public const string Identity = "*IDN?";
    public const string Trigger = "TRIG";
    public const string DisplayPageMeasure = "DISP:PAGE MEAS";
    public const string DisplayPageQuery = "DISP:PAGE?";
    public const string ComparatorOn = "COMP:STAT ON";
    public const string ComparatorStateQuery = "COMP:STAT?";
    public const string ScanMode = "SYST:MEASMODE SCAN";
    public const string SequentialMode = "SYST:MEASMODE SEQ";
    public const string MeasureModeQuery = "SYST:MEASMODE?";

    /// <summary>比较器模式命令；仅接受 <c>ATOL</c>/<c>PTOL</c>/<c>ABS</c>（忽略大小写与首尾空白）。</summary>
    /// <exception cref="ArgumentException"><paramref name="mode"/> 为 null、空白或非 ATOL/PTOL/ABS。</exception>
    public static string ComparatorMode(string? mode)
        => $"COMP:MODE {NormalizeMode(mode)}";

    public static string ChannelState(int channelId, bool on)
        => $"CHAN{channelId}:STAT {(on ? "ON" : "OFF")}";

    /// <summary>通道限值命令；限值按 InvariantCulture 与 <c>0.###</c> 输出。</summary>
    /// <exception cref="ArgumentException"><paramref name="mode"/> 为 null、空白或非 ATOL/PTOL/ABS。</exception>
    public static string ChannelLimit(int channelId, string? mode, bool upper, double value)
        => $"CHAN{channelId}:RES:{NormalizeMode(mode)}:{(upper ? "UPP" : "LOW")} "
           + value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>模式名归一化：只认 ATOL/PTOL/ABS（忽略大小写与首尾空白），其余显式报错。</summary>
    private static string NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            throw new ArgumentException("比较器模式不能为 null 或空白，只接受 ATOL/PTOL/ABS。", nameof(mode));
        }

        return mode.Trim().ToUpperInvariant() switch
        {
            "ATOL" => "ATOL",
            "PTOL" => "PTOL",
            "ABS" => "ABS",
            _ => throw new ArgumentException($"未知的比较器模式：“{mode}”，只接受 ATOL/PTOL/ABS。", nameof(mode))
        };
    }
}
