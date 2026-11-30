namespace AppFramework.Module.ResistanceTest.Models;

public sealed record ResistanceTestReading(
    int ChannelId,
    string Label,
    double? Value,
    double? RawValue,
    double? LowerLimit,
    double? UpperLimit,
    bool IsOk,
    string? RawResponse = null,
    string? Error = null);

public enum ResistanceTestOutcome { Ok, Ng, Invalid }

public sealed record ResistanceTestRunResult(
    string SubStationName,
    string SerialNumber,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyList<ResistanceTestReading> Readings,
    ResistanceTestOutcome Outcome,
    int Attempts = 0,
    string? Error = null,
    bool SafetyConfirmed = true)
{
    public bool IsOk => Outcome == ResistanceTestOutcome.Ok && SafetyConfirmed && Readings.Count > 0 && Readings.All(r => r.IsOk);
}
