using AppFramework.Core.Config.Model;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>绝缘电阻工位档案段：Keithley 2602 或 TH2690，按 EngineKind 校验对应仪表参数。</summary>
public sealed class InsulationResistanceProfileSection : IModuleProfileSection
{
    public string ModuleId { get; set; } = string.Empty;

    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 1;

    public List<InsulationResistanceChannelConfig> Channels { get; set; } = [];

    [ConfigRange(1000, 120000, DecimalPlaces = 0, Increment = 1000)]
    public int TriggerTimeoutMs { get; set; } = 5000;

    public double Compensation { get; set; }

    // Keithley 2602：电压固定 5V，但保留字段以便明确校验，禁止改成其他电压。
    [ConfigRange(5, 5, DecimalPlaces = 0, Increment = 1)]
    public double TestVoltage { get; set; } = 5;
    [ConfigRange(0.000000001, 1, DecimalPlaces = 9, Increment = 0.000001)]
    public double CurrentLimitA { get; set; } = 0.00001;
    [ConfigRange(0.000000001, 1, DecimalPlaces = 9, Increment = 0.000001)]
    public double CurrentRangeA { get; set; } = 0.00001;
    [ConfigRange(0.001, 10, DecimalPlaces = 3, Increment = 0.1)]
    public double Nplc { get; set; } = 1;
    [ConfigRange(0, 3600, DecimalPlaces = 1, Increment = 0.1)]
    public double SoakSeconds { get; set; } = 1;
    [ConfigRange(0, 3600, DecimalPlaces = 3, Increment = 0.001)]
    public double SampleOffsetSeconds { get; set; } = 0.1;
    [ConfigRange(0, 100, DecimalPlaces = 2, Increment = 0.1)]
    public double VoltageTolerancePercent { get; set; } = 2;
    [ConfigRange(0, 1, DecimalPlaces = 9, Increment = 0.000001)]
    public double MinReportableCurrentA { get; set; } = 1e-9;
    public int SerialChannel { get; set; } = 1;

    public Th2690ProfileSettings Th2690 { get; set; } = new();

    public InsulationResistanceEngineKind EngineKind { get; set; } = InsulationResistanceEngineKind.Keithley2602;
}

public sealed class InsulationResistanceChannelConfig
{
    public int ChannelId { get; set; }
    public string Label { get; set; } = string.Empty;
    public double? LowerLimit { get; set; }
    public double? UpperLimit { get; set; }
    public double Compensation { get; set; }
    public bool Enabled { get; set; }
}
