using AppFramework.Hardware.Instrument;
using AppFramework.Module.EcgResistance.Models;

namespace AppFramework.Module.EcgResistance.Testing;

public interface IEcgResistanceEngine
{
    IReadOnlyList<SectionValidationError> ValidateProfile(EcgResistanceProfileSection profile);

    Task PrepareAsync(IInstrumentDevice instrument, EcgResistanceProfileSection profile,
        EcgResistanceSubStation subStation, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task ReleaseAsync(IInstrumentDevice instrument, EcgResistanceProfileSection profile,
        EcgResistanceSubStation subStation, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<EcgResistanceRunResult> RunAsync(IInstrumentDevice instrument,
        EcgResistanceProfileSection profile, EcgResistanceSubStation subStation,
        CancellationToken cancellationToken = default);

    bool RequiresSafetyFixture => false;
    bool RequiresSafetyFixtureFor(EcgResistanceProfileSection profile) => RequiresSafetyFixture;
    bool IsSafetyFixtureConfigured => true;
    bool IsSafetyFixtureConfiguredFor(EcgResistanceProfileSection profile) => IsSafetyFixtureConfigured;
    bool RequiresSafetyConfirmation => false;
    bool RequiresSafetyConfirmationFor(EcgResistanceProfileSection profile) => RequiresSafetyConfirmation;
    bool LatchesSafetyFault => false;
    bool LatchesSafetyFaultFor(EcgResistanceProfileSection profile) => LatchesSafetyFault;
    Task<bool> IsSafetyRecoveredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    Task<bool> IsSafetyRecoveredAsync(EcgResistanceProfileSection profile, CancellationToken cancellationToken = default) =>
        IsSafetyRecoveredAsync(cancellationToken);
    IReadOnlyList<EcgResistanceDebugCommand> GetDebugCommands() => [];
    IReadOnlyList<EcgResistanceDebugCommand> GetDebugCommandsFor(EcgResistanceProfileSection profile) => GetDebugCommands();
}

public sealed record EcgResistanceDebugCommand(string Command, bool Query);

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

public static class EcgResistanceEngineSupport
{
    public static List<EcgResistanceReading> FailureReadings(
        EcgResistanceProfileSection profile, EcgResistanceSubStation sub, string? error = null) =>
    [
        .. profile.Channels.Where(c => c.Enabled && c.ChannelId >= sub.FirstChannel && c.ChannelId <= sub.LastChannel)
            .OrderBy(c => c.ChannelId)
            .Select(c => new EcgResistanceReading(c.ChannelId,
                string.IsNullOrWhiteSpace(c.Label) ? $"CH{c.ChannelId}" : c.Label.Trim(),
                null, null, c.LowerLimit, c.UpperLimit, false, Error: error))
    ];

    public static EcgResistanceRunResult Failure(
        EcgResistanceProfileSection profile, EcgResistanceSubStation sub, string error,
        DateTimeOffset startedAt, int attempts = 0, EcgResistanceOutcome outcome = EcgResistanceOutcome.Invalid) =>
        new(sub.Name, string.Empty, startedAt, DateTimeOffset.Now, FailureReadings(profile, sub, error), outcome, attempts, error);

    public static double Compensate(EcgResistanceProfileSection profile, EcgResistanceChannelConfig channel, double raw) =>
        raw + profile.Compensation + channel.Compensation;

    public static bool InRange(EcgResistanceChannelConfig channel, double value) =>
        channel.LowerLimit is { } lower && channel.UpperLimit is { } upper && value >= lower && value <= upper;
}
