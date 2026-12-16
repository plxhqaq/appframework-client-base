namespace AppFramework.Module.Capacitance.Models;

public sealed record CapacitanceReading(
    int ChannelId,
    string Label,
    double? Value,
    double? RawValue,
    double? LowerLimit,
    double? UpperLimit,
    bool IsOk,
    string? RawResponse = null,
    string? Error = null,
    string? Unit = null);

public enum CapacitanceOutcome { Ok, Ng, Invalid }

public sealed record CapacitanceRunResult(
    string SubStationName,
    string SerialNumber,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyList<CapacitanceReading> Readings,
    CapacitanceOutcome Outcome,
    int Attempts = 0,
    string? Error = null,
    bool SafetyConfirmed = true)
{
    public bool IsOk => Outcome == CapacitanceOutcome.Ok && SafetyConfirmed && Readings.Count > 0 && Readings.All(r => r.IsOk);
}
