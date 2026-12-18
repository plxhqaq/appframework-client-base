using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

public interface ICapacitanceEngine
{
    IReadOnlyList<SectionValidationError> ValidateProfile(CapacitanceProfileSection profile);

    Task PrepareAsync(IInstrumentDevice instrument, CapacitanceProfileSection profile,
        CapacitanceSubStation subStation, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task ReleaseAsync(IInstrumentDevice instrument, CapacitanceProfileSection profile,
        CapacitanceSubStation subStation, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<CapacitanceRunResult> RunAsync(IInstrumentDevice instrument,
        CapacitanceProfileSection profile, CapacitanceSubStation subStation,
        CancellationToken cancellationToken = default);

    IReadOnlyList<CapacitanceDebugCommand> GetDebugCommands() => [];
    IReadOnlyList<CapacitanceDebugCommand> GetDebugCommandsFor(CapacitanceProfileSection profile) => GetDebugCommands();
}

public sealed record CapacitanceDebugCommand(string Command, bool Query);

/// <summary>将档案超时传递到 IInstrumentDevice 查询；仪表传输差异由各引擎隔离。</summary>
public sealed class InstrumentCommandAdapter(IInstrumentDevice device)
{
    private readonly IInstrumentDevice _device = device ?? throw new ArgumentNullException(nameof(device));

    public async Task<string> QueryAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            return await _device.QueryAsync(command, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"仪器查询超时（{timeout.TotalMilliseconds:0}ms）");
        }
    }

    public Task SendAsync(string command, CancellationToken cancellationToken = default)
        => _device.SendAsync(command, cancellationToken);
}

public static class CapacitanceEngineSupport
{
    /// <summary>有效显示单位：电容类功能用档案设置单位，其他功能沿用功能自身单位。</summary>
    public static string DisplayUnit(CapacitanceProfileSection profile)
    {
        string baseUnit = Uc2836BMeasurementFunctions.UnitSymbol(profile.MeasurementFunction);
        return string.Equals(baseUnit, "F", StringComparison.Ordinal)
            ? CapacitanceUnits.Normalize(profile.DisplayUnit)
            : baseUnit;
    }

    public static double ConvertToDisplayUnit(CapacitanceProfileSection profile, double baseValue)
    {
        string baseUnit = Uc2836BMeasurementFunctions.UnitSymbol(profile.MeasurementFunction);
        return string.Equals(baseUnit, "F", StringComparison.Ordinal)
            ? CapacitanceUnits.ConvertFromBase(baseValue, profile.DisplayUnit)
            : baseValue;
    }

    public static List<CapacitanceReading> FailureReadings(
        CapacitanceProfileSection profile, CapacitanceSubStation sub, string? error = null)
    {
        string unit = DisplayUnit(profile);
        return
        [
            .. profile.Channels.Where(c => c.Enabled)
                .OrderBy(c => c.ChannelId)
                .Select(c => new CapacitanceReading(c.ChannelId,
                    string.IsNullOrWhiteSpace(c.Label) ? $"CH{c.ChannelId}" : c.Label.Trim(),
                    null, null, c.LowerLimit, c.UpperLimit, false, Error: error, Unit: unit))
        ];
    }

    public static CapacitanceRunResult Failure(
        CapacitanceProfileSection profile, CapacitanceSubStation sub, string error,
        DateTimeOffset startedAt, int attempts = 0, CapacitanceOutcome outcome = CapacitanceOutcome.Invalid) =>
        new(sub.Name, string.Empty, startedAt, DateTimeOffset.Now, FailureReadings(profile, sub, error), outcome, attempts, error,
            DisplayUnit(profile));

    public static double Compensate(CapacitanceProfileSection profile, CapacitanceChannelConfig channel, double raw) =>
        ConvertToDisplayUnit(profile, raw) * channel.CorrectionK + channel.CorrectionB;

    public static bool InRange(CapacitanceChannelConfig channel, double value)
    {
        if (!string.IsNullOrWhiteSpace(channel.RangeText))
        {
            RangeCollection range = RangeCollection.Parse(channel.RangeText);
            if (!range.IsEmpty) return range.IsInRange(value);
        }
        return channel.LowerLimit is { } lower && channel.UpperLimit is { } upper && value >= lower && value <= upper;
    }
}
