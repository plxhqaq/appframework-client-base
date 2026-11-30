using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.UI.ViewModels;

namespace AppFramework.Module.InsulationResistance.UI;

public static class InsulationResistanceDefinition
{
    public static readonly ResistanceTestDefinition Instance = new(
        "InsulationResistance", "MOD_InsulationResistance", "Keithley2602",
        ResistanceTestEngineKind.Keithley2602, "Ω", static () => new ResistanceTestProfileSection
        {
            ModuleId = "InsulationResistance",
            ChannelCount = 1,
            Channels = [ResistanceTestDefinition.Channel(1, 1_000_000, 1_000_000_000_000, true)],
            CurrentLimitA = 0.00001,
            CurrentRangeA = 0.00001,
            MinReportableCurrentA = 0.000000001,
            TestVoltage = 5,
            EngineKind = ResistanceTestEngineKind.Keithley2602,
        })
    {
        SupportedInstrumentTypeIds = [HardwareDeviceTypes.Keithley2602, HardwareDeviceTypes.TH2690],
        SupportedEngineKinds = [ResistanceTestEngineKind.Keithley2602, ResistanceTestEngineKind.Th2690]
    };
}

public sealed class InsulationResistanceProfileSectionEditorViewModel()
    : ResistanceTestProfileSectionEditorViewModel(InsulationResistanceDefinition.Instance);
