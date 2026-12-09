namespace AppFramework.Module.EcgResistance.Models;

public sealed record EcgResistanceReading(
    int ChannelId,
    string Label,
    double? Value,
    double? RawValue,
    double? LowerLimit,
    double? UpperLimit,
    bool IsOk,
    string? RawResponse = null,
    string? Error = null);

public enum EcgResistanceOutcome { Ok, Ng, Invalid }

public sealed record EcgResistanceRunResult(
    string SubStationName,
    string SerialNumber,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyList<EcgResistanceReading> Readings,
    EcgResistanceOutcome Outcome,
    int Attempts = 0,
    string? Error = null,
    bool SafetyConfirmed = true)
{
    public bool IsOk => Outcome == EcgResistanceOutcome.Ok && SafetyConfirmed && Readings.Count > 0 && Readings.All(r => r.IsOk);
}
