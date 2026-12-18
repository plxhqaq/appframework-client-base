using System.Globalization;

namespace AppFramework.Module.InternalResistance.Instrument;

/// <summary>单通道读数（RawValue 为仪器原值 Ω）。</summary>
public readonly record struct Th2518A30Reading(int ChannelId, double RawValue, bool StatusOk);

/// <summary>
/// TRIG 响应解析：兼容现场三种格式——
/// 开比较器 <c>+01,+9.90000E+37,+02;+02,...</c>（通道号、测量值、结果，+01=OK / +02=NG）；
/// 关比较器 <c>+01,+9.90000E+37;+02,...</c>（无结果段）；
/// 旧样例 <c>CH01,10.5,+01</c>（带 CH 前缀）。
/// 结果仅作解析透传，判定始终由软件按档案范围执行。
/// </summary>
public static class Th2518A30ResponseParser
{
    public static IReadOnlyDictionary<int, Th2518A30Reading> Parse(string? response)
    {
        Dictionary<int, Th2518A30Reading> readings = [];
        if (string.IsNullOrWhiteSpace(response))
        {
            return readings;
        }

        foreach (string segment in response.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = segment.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            if (!TryParseChannelId(parts[0], out int channelId)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value))
            {
                continue;
            }

            // 无结果段（比较器关闭）视为中性 OK；有结果段时仅 +01 为 OK（旧格式 +00 亦为 NG）。
            bool ok = parts.Length < 3 || string.Equals(parts[2], "+01", StringComparison.OrdinalIgnoreCase);
            readings[channelId] = new Th2518A30Reading(channelId, value, ok);
        }

        return readings;
    }

    private static bool TryParseChannelId(string token, out int channelId)
    {
        string text = token.Trim();
        if (text.StartsWith("CH", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out channelId)
            && channelId >= 1;
    }
}
