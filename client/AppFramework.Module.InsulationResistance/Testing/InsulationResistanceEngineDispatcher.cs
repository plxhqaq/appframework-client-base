using AppFramework.Hardware.Instrument;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

public sealed class InsulationResistanceEngineDispatcher(
    IInsulationResistanceEngine keithley2602,
    IInsulationResistanceEngine th2690) : IInsulationResistanceEngine
{
    private readonly IInsulationResistanceEngine _keithley2602 = keithley2602 ?? throw new ArgumentNullException(nameof(keithley2602));
    private readonly IInsulationResistanceEngine _th2690 = th2690 ?? throw new ArgumentNullException(nameof(th2690));

    public bool RequiresSafetyFixture => _keithley2602.RequiresSafetyFixture || _th2690.RequiresSafetyFixture;
    public bool RequiresSafetyFixtureFor(InsulationResistanceProfileSection profile) => Select(profile).RequiresSafetyFixture;
    public bool IsSafetyFixtureConfigured => _keithley2602.IsSafetyFixtureConfigured && _th2690.IsSafetyFixtureConfigured;
    public bool IsSafetyFixtureConfiguredFor(InsulationResistanceProfileSection profile) => Select(profile).IsSafetyFixtureConfigured;
    public bool RequiresSafetyConfirmation => _keithley2602.RequiresSafetyConfirmation || _th2690.RequiresSafetyConfirmation;
    public bool RequiresSafetyConfirmationFor(InsulationResistanceProfileSection profile) => Select(profile).RequiresSafetyConfirmation;
    public bool LatchesSafetyFault => _keithley2602.LatchesSafetyFault || _th2690.LatchesSafetyFault;
    public bool LatchesSafetyFaultFor(InsulationResistanceProfileSection profile) => Select(profile).LatchesSafetyFault;

    public Task<bool> IsSafetyRecoveredAsync(InsulationResistanceProfileSection profile, CancellationToken cancellationToken = default) =>
        Select(profile).IsSafetyRecoveredAsync(profile, cancellationToken);

    public IReadOnlyList<SectionValidationError> ValidateProfile(InsulationResistanceProfileSection profile) =>
        Select(profile).ValidateProfile(profile);

    public Task PrepareAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
        InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default) =>
        Select(profile).PrepareAsync(instrument, profile, subStation, cancellationToken);

    public Task ReleaseAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
        InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default) =>
        Select(profile).ReleaseAsync(instrument, profile, subStation, cancellationToken);

    public Task<InsulationResistanceRunResult> RunAsync(IInstrumentDevice instrument,
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
        CancellationToken cancellationToken = default) =>
        Select(profile).RunAsync(instrument, profile, subStation, cancellationToken);

    public IReadOnlyList<InsulationResistanceDebugCommand> GetDebugCommands() =>
        _keithley2602.GetDebugCommands()
            .Concat(_th2690.GetDebugCommands())
            .DistinctBy(command => $"{command.Query}:{command.Command}")
            .ToArray();

    public IReadOnlyList<InsulationResistanceDebugCommand> GetDebugCommandsFor(InsulationResistanceProfileSection profile) =>
        Select(profile).GetDebugCommandsFor(profile);

    private IInsulationResistanceEngine Select(InsulationResistanceProfileSection profile) => profile.EngineKind switch
    {
        InsulationResistanceEngineKind.Keithley2602 => _keithley2602,
        InsulationResistanceEngineKind.Th2690 => _th2690,
        _ => throw new InvalidOperationException("绝缘电阻模块不支持该引擎")
    };
}
