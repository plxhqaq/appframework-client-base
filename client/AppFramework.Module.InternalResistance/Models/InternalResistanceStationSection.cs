using System.Text.Json;
using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InternalResistance.Models;

/// <summary>内腔电阻工位段（序列化进 StationHardwareConfig.ModuleSectionJson）。</summary>
public sealed class InternalResistanceStationSection
{
    /// <summary>序列号首地址（DM+数字或纯数字；留空按 PLC 工位号使用默认条码地址）</summary>
    public string SerialNumberStartAddress { get; set; } = string.Empty;

    [ConfigRange(1, 24, DecimalPlaces = 0, Increment = 1)]
    public int BarcodeLength { get; set; } = 19;

    public bool TimestampFallbackWhenBarcodeEmpty { get; set; } = true;

    /// <summary>等待 PLC 收结果完成信号超时（毫秒）；超时只记日志并继续后续流程</summary>
    [ConfigRange(100, 60000, DecimalPlaces = 0, Increment = 100)]
    public int ResultReceivedTimeoutMs { get; set; } = 1000;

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
