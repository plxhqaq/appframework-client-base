using System.Text.Json;

namespace AppFramework.Module.Capacitance.Models;

public static class CapacitanceStationSectionSerializer
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static CapacitanceStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            CapacitanceStationSection? section = JsonSerializer.Deserialize<CapacitanceStationSection>(json, Options);
            if (section is null) return new();
            section.SubStations ??= [new()];
            return section;
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public static string Serialize(CapacitanceStationSection section) => JsonSerializer.Serialize(section, Options);
}
