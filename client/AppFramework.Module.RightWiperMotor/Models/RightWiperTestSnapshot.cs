namespace AppFramework.Module.RightWiperMotor.Models;

public sealed record RightWiperTestSnapshot(
    string ModuleId,
    int StationNumber,
    string StationName,
    string SerialNumber,
    string ProfileName,
    DateTime StartedAt,
    DateTime FinishedAt,
    bool Completed,
    bool OverallOk,
    string? Error,
    IReadOnlyList<RightWiperNumericTestResult> NumericResults,
    IReadOnlyList<string> Messages,
    bool? RotationDirectionPassed = null,
    int? RotationDirectionRaw = null,
    bool? TakebackHallPassed = null,
    IReadOnlyList<int>? TakebackHallSequence = null,
    bool AlarmAborted = false)
{
    public static RightWiperTestSnapshot Empty(
        int stationNumber,
        string stationName,
        string profileName,
        DateTime now) => new(
            RightWiperContext.ModuleIdValue,
            stationNumber,
            stationName,
            string.Empty,
            profileName,
            now,
            now,
            false,
            false,
            null,
            [],
            []);
}
