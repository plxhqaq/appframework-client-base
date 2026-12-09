using System.Text.Json;

namespace AppFramework.Module.EcgResistance.Models;

public static class EcgResistanceStationSectionSerializer
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static EcgResistanceStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            EcgResistanceStationSection? section = JsonSerializer.Deserialize<EcgResistanceStationSection>(json, Options);
            if (section is null) return new();
            section.SubStations ??= [new()];
            return section;
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public static string Serialize(EcgResistanceStationSection section) => JsonSerializer.Serialize(section, Options);
}
