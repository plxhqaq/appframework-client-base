using System.Globalization;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>ECG 复用的 TH2518A-30 命令；上下限与补偿由软件判定。</summary>
/// <remarks>
/// <para>
/// 与内阻模块的 <c>AppFramework.Module.InternalResistance.Instrument.Th2518A30Commands</c> 逐条一致。
/// 两份实现是刻意保留的模块隔离（ECG 不依赖内阻程序集），漂移由
/// <c>Th2518A30CommandParityTests</c> 护栏拦截；现场改拼写必须同步改两处。
/// </para>
/// <para>
/// 命令文本已与现场在用老程序的 <c>TH2518_SCPI.cs</c> 逐字符核对一致。
/// 尚无手册可核的三条写入命令（<c>SYST:MEASMODE SCAN/SEQ</c>、<c>CHANn:RES:MODE:LOW</c>）
/// 在老程序里从未被下发过，现场需用调试面板自由命令框实测确认。
/// </para>
/// </remarks>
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
