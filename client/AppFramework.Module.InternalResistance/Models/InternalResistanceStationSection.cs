using System.Text.Json;
using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InternalResistance.Models;

/// <summary>内腔电阻工位段（序列化进 StationHardwareConfig.ModuleSectionJson）。</summary>
public sealed class InternalResistanceStationSection
{
    [ConfigRange(1, 24, DecimalPlaces = 0, Increment = 1)]
    public int BarcodeLength { get; set; } = 19;

    [ConfigRange(0, 10, DecimalPlaces = 0, Increment = 1)]
    public int NgRetryCount { get; set; } = 2;

    public bool TimestampFallbackWhenBarcodeEmpty { get; set; } = true;

    /// <summary>工站内部 PLC 心跳回显地址（空 = 不读回显）</summary>
    public string PlcHeartbeatReadAddress { get; set; } = string.Empty;

    /// <summary>工站内部 PLC 心跳写入地址（空 = 不写心跳）</summary>
    public string PlcHeartbeatWriteAddress { get; set; } = string.Empty;

    [ConfigRange(100, 60000, DecimalPlaces = 0, Increment = 1)]
    public int PlcHeartbeatPeriodMs { get; set; } = 1000;

    [ConfigRange(100, 120000, DecimalPlaces = 0, Increment = 1)]
    public int PlcHeartbeatTimeoutMs { get; set; } = 3000;

    public List<InternalResistanceSubStation> SubStations { get; set; } = InternalResistanceSubStation.CreateDefaults();
}

/// <summary>工位段 JSON 读写（宿主原样保存，不解析）。</summary>
public static class InternalResistanceStationSectionSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static InternalResistanceStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new InternalResistanceStationSection();
        }

        try
        {
            InternalResistanceStationSection? section =
                JsonSerializer.Deserialize<InternalResistanceStationSection>(json, Options);
            if (section is null)
            {
                return new InternalResistanceStationSection();
            }
            section.SubStations ??= InternalResistanceSubStation.CreateDefaults();
            return section;
        }
        catch (JsonException)
        {
            return new InternalResistanceStationSection();
        }
    }

    public static string Serialize(InternalResistanceStationSection section)
        => JsonSerializer.Serialize(section, Options);
}
