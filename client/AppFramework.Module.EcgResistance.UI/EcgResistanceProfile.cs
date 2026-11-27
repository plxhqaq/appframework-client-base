using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.UI.ViewModels;

namespace AppFramework.Module.EcgResistance.UI;

public static class EcgResistanceDefinition
{
    public static readonly ResistanceTestDefinition Instance = new(
        "EcgResistance", "MOD_EcgResistance", "TH2518A30",
        ResistanceTestEngineKind.Th2518A30, "Ω", static () => new ResistanceTestProfileSection
        {
            ModuleId = "EcgResistance",
            ChannelCount = 16,
            Channels = [.. Enumerable.Range(1, 16)
                .Select(id => ResistanceTestDefinition.Channel(id, 0, 1000, id == 1))],
            EngineKind = ResistanceTestEngineKind.Th2518A30,
        });
}

public sealed class EcgResistanceProfileSectionEditorViewModel()
    : ResistanceTestProfileSectionEditorViewModel(EcgResistanceDefinition.Instance);
