using AppFramework.Core.Config.Model;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.Capacitance.Models;

/// <summary>电容工位档案段：只包含通用串口 LCR 需要的参数。</summary>
public sealed class CapacitanceProfileSection : IModuleProfileSection
{
    public string ModuleId { get; set; } = string.Empty;

    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 1;

    public List<CapacitanceChannelConfig> Channels { get; set; } = [];

    [ConfigRange(1000, 120000, DecimalPlaces = 0, Increment = 1000)]
    public int TriggerTimeoutMs { get; set; } = 5000;

    public double Compensation { get; set; }

    [ConfigRange(1, 1000000, DecimalPlaces = 0, Increment = 1)]
    public double FrequencyHz { get; set; } = 1000;
    [ConfigRange(0.001, 10, DecimalPlaces = 3, Increment = 0.1)]
    public double AcVoltage { get; set; } = 1;
    public string MeasurementFunction { get; set; } = "Cp";
    public List<string> SetupCommands { get; set; } = [];
    public string QueryCommand { get; set; } = string.Empty;
}

public sealed class CapacitanceChannelConfig
{
    public int ChannelId { get; set; }
    public string Label { get; set; } = string.Empty;
    public double? LowerLimit { get; set; }
    public double? UpperLimit { get; set; }
    public double Compensation { get; set; }
    public bool Enabled { get; set; }
}
