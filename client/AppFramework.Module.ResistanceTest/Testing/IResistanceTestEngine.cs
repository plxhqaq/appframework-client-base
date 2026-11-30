using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

public interface IResistanceTestEngine
{
    IReadOnlyList<SectionValidationError> ValidateProfile(ResistanceTestProfileSection profile);

    Task PrepareAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
        ResistanceTestSubStation subStation, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task ReleaseAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
        ResistanceTestSubStation subStation, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<ResistanceTestRunResult> RunAsync(IInstrumentDevice instrument,
        ResistanceTestProfileSection profile, ResistanceTestSubStation subStation,
        CancellationToken cancellationToken = default);

    bool RequiresSafetyFixture => false;
    bool RequiresSafetyFixtureFor(ResistanceTestProfileSection profile) => RequiresSafetyFixture;
    bool IsSafetyFixtureConfigured => true;
    bool IsSafetyFixtureConfiguredFor(ResistanceTestProfileSection profile) => IsSafetyFixtureConfigured;
    bool RequiresSafetyConfirmation => false;
    bool RequiresSafetyConfirmationFor(ResistanceTestProfileSection profile) => RequiresSafetyConfirmation;
    bool LatchesSafetyFault => false;
    bool LatchesSafetyFaultFor(ResistanceTestProfileSection profile) => LatchesSafetyFault;
    Task<bool> IsSafetyRecoveredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    Task<bool> IsSafetyRecoveredAsync(ResistanceTestProfileSection profile, CancellationToken cancellationToken = default) =>
        IsSafetyRecoveredAsync(cancellationToken);
    IReadOnlyList<ResistanceTestDebugCommand> GetDebugCommands() => [];
    IReadOnlyList<ResistanceTestDebugCommand> GetDebugCommandsFor(ResistanceTestProfileSection profile) => GetDebugCommands();
}

public sealed record ResistanceTestDebugCommand(string Command, bool Query);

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

public static class ResistanceTestEngineSupport
{
    public static List<ResistanceTestReading> FailureReadings(
        ResistanceTestProfileSection profile, ResistanceTestSubStation sub, string? error = null) =>
    [
        .. profile.Channels.Where(c => c.Enabled && c.ChannelId >= sub.FirstChannel && c.ChannelId <= sub.LastChannel)
            .OrderBy(c => c.ChannelId)
            .Select(c => new ResistanceTestReading(c.ChannelId,
                string.IsNullOrWhiteSpace(c.Label) ? $"CH{c.ChannelId}" : c.Label.Trim(),
                null, null, c.LowerLimit, c.UpperLimit, false, Error: error))
    ];

    public static ResistanceTestRunResult Failure(
        ResistanceTestProfileSection profile, ResistanceTestSubStation sub, string error,
        DateTimeOffset startedAt, int attempts = 0, ResistanceTestOutcome outcome = ResistanceTestOutcome.Invalid) =>
        new(sub.Name, string.Empty, startedAt, DateTimeOffset.Now, FailureReadings(profile, sub, error), outcome, attempts, error);

    public static double Compensate(ResistanceTestProfileSection profile, ResistanceTestChannelConfig channel, double raw) =>
        raw + profile.Compensation + channel.Compensation;

    public static bool InRange(ResistanceTestChannelConfig channel, double value) =>
        channel.LowerLimit is { } lower && channel.UpperLimit is { } upper && value >= lower && value <= upper;
}
