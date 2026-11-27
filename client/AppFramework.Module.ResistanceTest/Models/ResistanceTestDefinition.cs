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
