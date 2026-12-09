using AppFramework.Core.Config.Model;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.EcgResistance.Models;

/// <summary>ECG 电阻工位档案段：TH2518A-30 扫描采集，上下限与补偿由软件判定。</summary>
public sealed class EcgResistanceProfileSection : IModuleProfileSection
{
    public string ModuleId { get; set; } = string.Empty;

    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 1;

    public List<EcgResistanceChannelConfig> Channels { get; set; } = [];

    [ConfigRange(1000, 120000, DecimalPlaces = 0, Increment = 1000)]
    public int TriggerTimeoutMs { get; set; } = 5000;

    public double Compensation { get; set; }
}

public sealed class EcgResistanceChannelConfig
{
    public int ChannelId { get; set; }
    public string Label { get; set; } = string.Empty;
    public double? LowerLimit { get; set; }
    public double? UpperLimit { get; set; }
    public double Compensation { get; set; }
    public bool Enabled { get; set; }
}
