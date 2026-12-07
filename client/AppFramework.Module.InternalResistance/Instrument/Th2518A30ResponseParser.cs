using System.Globalization;

namespace AppFramework.Module.InternalResistance.Instrument;

/// <summary>单通道读数（RawValue 为仪器原值，不叠加补偿）。</summary>
public readonly record struct Th2518A30Reading(int ChannelId, double RawValue, bool StatusOk);

/// <summary>TRIG 响应解析：`CHn,value,status;...`，status="+01" 为 OK。</summary>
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
            if (parts.Length < 3)
            {
                continue;
            }

            if (!parts[0].StartsWith("CH", StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(parts[0][2..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int channelId)
                || channelId < 1
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value))
            {
                continue;
            }

            bool ok = string.Equals(parts[2], "+01", StringComparison.OrdinalIgnoreCase);
            readings[channelId] = new Th2518A30Reading(channelId, value, ok);
        }

        return readings;
    }
}
