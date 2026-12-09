using System.Text.Json;

namespace AppFramework.Module.InsulationResistance.Models;

public static class InsulationResistanceStationSectionSerializer
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static InsulationResistanceStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            InsulationResistanceStationSection? section = JsonSerializer.Deserialize<InsulationResistanceStationSection>(json, Options);
            if (section is null) return new();
            section.SubStations ??= [new()];
            return section;
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public static string Serialize(InsulationResistanceStationSection section) => JsonSerializer.Serialize(section, Options);
}
