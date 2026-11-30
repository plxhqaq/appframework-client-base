using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

public sealed class InsulationResistanceEngineDispatcher(
    IResistanceTestEngine keithley2602,
    IResistanceTestEngine th2690) : IResistanceTestEngine
{
    private readonly IResistanceTestEngine _keithley2602 = keithley2602 ?? throw new ArgumentNullException(nameof(keithley2602));
    private readonly IResistanceTestEngine _th2690 = th2690 ?? throw new ArgumentNullException(nameof(th2690));

    public bool RequiresSafetyFixture => _keithley2602.RequiresSafetyFixture || _th2690.RequiresSafetyFixture;
    public bool RequiresSafetyFixtureFor(ResistanceTestProfileSection profile) => Select(profile).RequiresSafetyFixture;
    public bool IsSafetyFixtureConfigured => _keithley2602.IsSafetyFixtureConfigured && _th2690.IsSafetyFixtureConfigured;
    public bool IsSafetyFixtureConfiguredFor(ResistanceTestProfileSection profile) => Select(profile).IsSafetyFixtureConfigured;
    public bool RequiresSafetyConfirmation => _keithley2602.RequiresSafetyConfirmation || _th2690.RequiresSafetyConfirmation;
    public bool RequiresSafetyConfirmationFor(ResistanceTestProfileSection profile) => Select(profile).RequiresSafetyConfirmation;
    public bool LatchesSafetyFault => _keithley2602.LatchesSafetyFault || _th2690.LatchesSafetyFault;
    public bool LatchesSafetyFaultFor(ResistanceTestProfileSection profile) => Select(profile).LatchesSafetyFault;

    public Task<bool> IsSafetyRecoveredAsync(ResistanceTestProfileSection profile, CancellationToken cancellationToken = default) =>
        Select(profile).IsSafetyRecoveredAsync(profile, cancellationToken);

    public IReadOnlyList<SectionValidationError> ValidateProfile(ResistanceTestProfileSection profile) =>
        Select(profile).ValidateProfile(profile);

    public Task PrepareAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
        ResistanceTestSubStation subStation, CancellationToken cancellationToken = default) =>
        Select(profile).PrepareAsync(instrument, profile, subStation, cancellationToken);

    public Task ReleaseAsync(IInstrumentDevice instrument, ResistanceTestProfileSection profile,
        ResistanceTestSubStation subStation, CancellationToken cancellationToken = default) =>
        Select(profile).ReleaseAsync(instrument, profile, subStation, cancellationToken);

    public Task<ResistanceTestRunResult> RunAsync(IInstrumentDevice instrument,
        ResistanceTestProfileSection profile, ResistanceTestSubStation subStation,
        CancellationToken cancellationToken = default) =>
        Select(profile).RunAsync(instrument, profile, subStation, cancellationToken);

    public IReadOnlyList<ResistanceTestDebugCommand> GetDebugCommands() =>
        _keithley2602.GetDebugCommands()
            .Concat(_th2690.GetDebugCommands())
            .DistinctBy(command => $"{command.Query}:{command.Command}")
            .ToArray();

    public IReadOnlyList<ResistanceTestDebugCommand> GetDebugCommandsFor(ResistanceTestProfileSection profile) =>
        Select(profile).GetDebugCommandsFor(profile);

    private IResistanceTestEngine Select(ResistanceTestProfileSection profile) => profile.EngineKind switch
    {
        ResistanceTestEngineKind.Keithley2602 => _keithley2602,
        ResistanceTestEngineKind.Th2690 => _th2690,
        _ => throw new InvalidOperationException("绝缘电阻模块不支持该引擎")
    };
}
