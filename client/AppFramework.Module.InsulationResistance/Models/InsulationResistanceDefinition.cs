using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>模块身份与仪表种类的稳定声明；默认值只是可编辑起点，不是工艺标准。</summary>
public sealed record InsulationResistanceDefinition(
    string ModuleId,
    string DisplayNameKey,
    string InstrumentTypeId,
    InsulationResistanceEngineKind EngineKind,
    string Unit,
    Func<InsulationResistanceProfileSection> CreateProfile)
{
    public IReadOnlyList<string> SupportedInstrumentTypeIds { get; init; } = [InstrumentTypeId];
    public IReadOnlyList<InsulationResistanceEngineKind> SupportedEngineKinds { get; init; } = [EngineKind];
    public bool SupportsEngineSelection => SupportedEngineKinds.Count > 1;

    public static InsulationResistanceDefinition Instance { get; } = new(
        "InsulationResistance", "MOD_InsulationResistance", "Keithley2602",
        InsulationResistanceEngineKind.Keithley2602, "Ω", static () => new InsulationResistanceProfileSection
        {
            ModuleId = "InsulationResistance",
            ChannelCount = 1,
            Channels = [Channel(1, 1_000_000, 1_000_000_000_000, true)],
            CurrentLimitA = 0.00001,
            CurrentRangeA = 0.00001,
            MinReportableCurrentA = 0.000000001,
            TestVoltage = 5,
            EngineKind = InsulationResistanceEngineKind.Keithley2602,
        })
    {
        SupportedInstrumentTypeIds = [HardwareDeviceTypes.Keithley2602, HardwareDeviceTypes.TH2690],
        SupportedEngineKinds = [InsulationResistanceEngineKind.Keithley2602, InsulationResistanceEngineKind.Th2690]
    };

    public static InsulationResistanceChannelConfig Channel(int id, double lower, double upper, bool enabled) => new()
    {
        ChannelId = id,
        Label = $"CH{id}",
        LowerLimit = lower,
        UpperLimit = upper,
        Enabled = enabled
    };
}

public enum InsulationResistanceEngineKind { Keithley2602, Th2690 }
