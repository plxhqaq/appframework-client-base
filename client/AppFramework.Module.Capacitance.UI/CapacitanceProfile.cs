using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.UI.ViewModels;

namespace AppFramework.Module.Capacitance.UI;

public static class CapacitanceDefinition
{
    public static readonly ResistanceTestDefinition Instance = new(
        "Capacitance", "MOD_Capacitance", "LcrSerial",
        ResistanceTestEngineKind.LcrSerial, "F", static () => new ResistanceTestProfileSection
        {
            ModuleId = "Capacitance",
            ChannelCount = 1,
            Channels = [ResistanceTestDefinition.Channel(1, 1e-9, 1e-3, true)],
            FrequencyHz = 1000,
            AcVoltage = 1,
            MeasurementFunction = "Cp",
            EngineKind = ResistanceTestEngineKind.LcrSerial,
        });
}

public sealed class CapacitanceProfileSectionEditorViewModel()
    : ResistanceTestProfileSectionEditorViewModel(CapacitanceDefinition.Instance);
