using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>协议样本确认前禁止自动测量；保留诊断驱动用于现场采集响应。</summary>
public sealed class Th2690InsulationEngine : IResistanceTestEngine
{
    public bool RequiresSafetyConfirmation => true;

    public IReadOnlyList<SectionValidationError> ValidateProfile(ResistanceTestProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<SectionValidationError> errors = [];
        if (profile.ChannelCount != 1 || profile.Channels.Count != 1 || profile.Channels[0].ChannelId != 1 || !profile.Channels[0].Enabled)
        {
            errors.Add(new("RT_Err_Th2690SingleChannel", nameof(profile.Channels)));
            return errors;
        }

        Th2690ProfileSettings settings = profile.Th2690;
        if (settings is null)
        {
            errors.Add(new("RT_Err_Th2690Settings", "Th2690"));
            return errors;
        }

        double voltage = settings.SourceVoltageV;
        if (!PositiveFinite(voltage) || voltage > 1000)
            errors.Add(new("RT_Err_Th2690Voltage", nameof(settings.SourceVoltageV)));
        int expectedSourceRange = voltage <= 20 ? 1 : 2;
        if (settings.SourceRange != expectedSourceRange || settings.SourceRange is < 1 or > 2)
            errors.Add(new("RT_Err_Th2690SourceRange", nameof(settings.SourceRange)));
        if (!Enum.IsDefined(settings.TestSpeed))
            errors.Add(new("RT_Err_Th2690Speed", nameof(settings.TestSpeed)));
        if (settings.ResistanceRange is < 1 or > 11)
            errors.Add(new("RT_Err_Th2690Range", nameof(settings.ResistanceRange)));
        if (!Enum.IsDefined(settings.CalculationMode))
            errors.Add(new("RT_Err_Th2690Mode", nameof(settings.CalculationMode)));
        if (!Enum.IsDefined(settings.GroundMode))
            errors.Add(new("RT_Err_Th2690Ground", nameof(settings.GroundMode)));
        if (!Enum.IsDefined(settings.SourceOffState))
            errors.Add(new("RT_Err_Th2690OffState", nameof(settings.SourceOffState)));
        if (settings.SourceRange == 2 && settings.SourceOffState == Th2690SourceOffState.HighImpedance)
            errors.Add(new("RT_Err_Th2690HighImpedanceRange", nameof(settings.SourceOffState)));
        if (!Enum.IsDefined(settings.CurrentLimitResistor))
            errors.Add(new("RT_Err_Th2690CurrentLimit", nameof(settings.CurrentLimitResistor)));
        if (!NonNegativeFinite(settings.TriggerDelaySeconds) || settings.TriggerDelaySeconds > 3600)
            errors.Add(new("RT_Err_Th2690TriggerDelay", nameof(settings.TriggerDelaySeconds)));
        if (!NonNegativeFinite(settings.SourceStartDelaySeconds) || settings.SourceStartDelaySeconds > 3600)
            errors.Add(new("RT_Err_Th2690SourceDelay", nameof(settings.SourceStartDelaySeconds)));

        double requiredMs = Math.Ceiling((settings.TriggerDelaySeconds + settings.SourceStartDelaySeconds) * 1000) + 1000;
        if (profile.TriggerTimeoutMs < requiredMs)
            errors.Add(new("RT_Err_Th2690Timeout", nameof(profile.TriggerTimeoutMs)));
        return errors;
    }

    public IReadOnlyList<ResistanceTestDebugCommand> GetDebugCommands() =>
    [
        new(AppFramework.Hardware.Instrument.TH2690.Th2690Commands.IdentityQuery, true),
        new(AppFramework.Hardware.Instrument.TH2690.Th2690Commands.SourceFunctionQuery, true),
        new(AppFramework.Hardware.Instrument.TH2690.Th2690Commands.AmmeterFunctionQuery, true),
        new(AppFramework.Hardware.Instrument.TH2690.Th2690Commands.AutoReturnQuery, true),
        new(AppFramework.Hardware.Instrument.TH2690.Th2690Commands.Stop, false),
        new(AppFramework.Hardware.Instrument.TH2690.Th2690Commands.SourceOff, false),
        new(AppFramework.Hardware.Instrument.TH2690.Th2690Commands.AmmeterOff, false),
    ];

    public Task<ResistanceTestRunResult> RunAsync(IInstrumentDevice instrument,
        ResistanceTestProfileSection profile, ResistanceTestSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (profile.EngineKind != ResistanceTestEngineKind.Th2690)
            throw new InvalidOperationException("TH2690 引擎只能执行 TH2690 档案");
        if (!string.Equals(instrument.TypeId, HardwareDeviceTypes.TH2690, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(Unavailable(profile, subStation, "绑定仪表不是 TH2690，禁止触发仪器"));

        return Task.FromResult(Unavailable(profile, subStation,
            "TH2690 自动测量协议尚未确认（响应格式、单位、超量程与新样本判据），禁止加压输出"));
    }

    private static ResistanceTestRunResult Unavailable(
        ResistanceTestProfileSection profile, ResistanceTestSubStation subStation, string error) =>
        ResistanceTestEngineSupport.Failure(profile, subStation, error, DateTimeOffset.Now) with { SafetyConfirmed = false };

    private static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;
}
