using System.Text.Json;

namespace AppFramework.Module.ResistanceTest.Models;

public static class ResistanceTestStationSectionSerializer
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static ResistanceTestStationSection Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            ResistanceTestStationSection? section = JsonSerializer.Deserialize<ResistanceTestStationSection>(json, Options);
            if (section is null) return new();
            section.SubStations ??= [new()];
            return section;
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public static string Serialize(ResistanceTestStationSection section) => JsonSerializer.Serialize(section, Options);
}
