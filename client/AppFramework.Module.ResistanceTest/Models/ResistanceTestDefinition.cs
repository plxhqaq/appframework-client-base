namespace AppFramework.Module.ResistanceTest.Models;

/// <summary>模块身份与仪表种类的稳定声明；默认值只是可编辑起点，不是工艺标准。</summary>
public sealed record ResistanceTestDefinition(
    string ModuleId,
    string DisplayNameKey,
    string InstrumentTypeId,
    ResistanceTestEngineKind EngineKind,
    string Unit,
    Func<ResistanceTestProfileSection> CreateProfile)
{
    public static readonly ResistanceTestDefinition Insulation = new(
        "InsulationResistance", "MOD_InsulationResistance", "Keithley2602",
        ResistanceTestEngineKind.Keithley2602, "Ω", static () => new ResistanceTestProfileSection
        {
            ModuleId = "InsulationResistance",
            ChannelCount = 1,
            Channels = [Channel(1, 1_000_000, 1_000_000_000_000, true)],
            CurrentLimitA = 0.00001,
            CurrentRangeA = 0.00001,
            MinReportableCurrentA = 0.000000001,
            TestVoltage = 5,
            EngineKind = ResistanceTestEngineKind.Keithley2602
        });

    public static readonly ResistanceTestDefinition Capacitance = new(
        "Capacitance", "MOD_Capacitance", "LcrSerial",
        ResistanceTestEngineKind.LcrSerial, "F", static () => new ResistanceTestProfileSection
        {
            ModuleId = "Capacitance",
            ChannelCount = 1,
            Channels = [Channel(1, 1e-9, 1e-3, true)],
            FrequencyHz = 1000,
            AcVoltage = 1,
            MeasurementFunction = "Cp",
            EngineKind = ResistanceTestEngineKind.LcrSerial
        });

    public static readonly ResistanceTestDefinition Ecg = new(
        "EcgResistance", "MOD_EcgResistance", "TH2518A30",
        ResistanceTestEngineKind.Th2518A30, "Ω", static () => new ResistanceTestProfileSection
        {
            ModuleId = "EcgResistance",
            ChannelCount = 16,
            Channels = [.. Enumerable.Range(1, 16).Select(id => Channel(id, 0, 1000, id == 1))],
            EngineKind = ResistanceTestEngineKind.Th2518A30
        });

    public static ResistanceTestChannelConfig Channel(int id, double lower, double upper, bool enabled) => new()
    {
        ChannelId = id,
        Label = $"CH{id}",
        LowerLimit = lower,
        UpperLimit = upper,
        Enabled = enabled
    };
}

public enum ResistanceTestEngineKind { Keithley2602, LcrSerial, Th2518A30 }
