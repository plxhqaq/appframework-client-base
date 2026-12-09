namespace AppFramework.Module.EcgResistance.Models;

/// <summary>模块身份与仪表种类的稳定声明；默认值只是可编辑起点，不是工艺标准。</summary>
public sealed record EcgResistanceDefinition(
    string ModuleId,
    string DisplayNameKey,
    string InstrumentTypeId,
    string Unit,
    Func<EcgResistanceProfileSection> CreateProfile)
{
    public IReadOnlyList<string> SupportedInstrumentTypeIds { get; init; } = [InstrumentTypeId];

    public static EcgResistanceDefinition Instance { get; } = new(
        "EcgResistance", "MOD_EcgResistance", "TH2518A30", "Ω", static () => new EcgResistanceProfileSection
        {
            ModuleId = "EcgResistance",
            ChannelCount = 16,
            Channels = [.. Enumerable.Range(1, 16)
                .Select(id => Channel(id, 0, 1000, id == 1))],
        });

    public static EcgResistanceChannelConfig Channel(int id, double lower, double upper, bool enabled) => new()
    {
        ChannelId = id,
        Label = $"CH{id}",
        LowerLimit = lower,
        UpperLimit = upper,
        Enabled = enabled
    };
}
