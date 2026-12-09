namespace AppFramework.Module.Capacitance.Models;

/// <summary>模块身份与仪表种类的稳定声明；默认值只是可编辑起点，不是工艺标准。</summary>
public sealed record CapacitanceDefinition(
    string ModuleId,
    string DisplayNameKey,
    string InstrumentTypeId,
    string Unit,
    Func<CapacitanceProfileSection> CreateProfile)
{
    public IReadOnlyList<string> SupportedInstrumentTypeIds { get; init; } = [InstrumentTypeId];

    public static CapacitanceDefinition Instance { get; } = new(
        "Capacitance", "MOD_Capacitance", "LcrSerial", "F", static () => new CapacitanceProfileSection
        {
            ModuleId = "Capacitance",
            ChannelCount = 1,
            Channels = [Channel(1, 1e-9, 1e-3, true)],
            FrequencyHz = 1000,
            AcVoltage = 1,
            MeasurementFunction = "Cp",
        });

    public static CapacitanceChannelConfig Channel(int id, double lower, double upper, bool enabled) => new()
    {
        ChannelId = id,
        Label = $"CH{id}",
        LowerLimit = lower,
        UpperLimit = upper,
        Enabled = enabled
    };
}
