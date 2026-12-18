namespace AppFramework.Module.InsulationResistance.Models;

public sealed record InsulationResistanceReading(
    int ChannelId,
    string Label,
    double? Value,
    double? RawValue,
    double? LowerLimit,
    double? UpperLimit,
    bool IsOk,
    string? RawResponse = null,
    string? Error = null);

public enum InsulationResistanceOutcome { Ok, Ng, Invalid }

public sealed record InsulationResistanceRunResult(
    string SubStationName,
    string SerialNumber,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyList<InsulationResistanceReading> Readings,
    InsulationResistanceOutcome Outcome,
    int Attempts = 0,
    string? Error = null,
    string DisplayUnit = InsulationResistanceUnits.Default)
{
    public bool IsOk => Outcome == InsulationResistanceOutcome.Ok && Readings.Count > 0 && Readings.All(r => r.IsOk);
}
