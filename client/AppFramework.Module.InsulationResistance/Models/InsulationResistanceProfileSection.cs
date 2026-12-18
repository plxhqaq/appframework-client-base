using AppFramework.Core.Config.Model;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>绝缘电阻工位档案段（TH2690）。</summary>
public sealed class InsulationResistanceProfileSection : IModuleProfileSection
{
    public string ModuleId { get; set; } = "InsulationResistance";

    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 1;

    public List<InsulationResistanceChannelConfig> Channels { get; set; } = [InsulationResistanceDefinition.Channel(1, 1_000_000, 1_000_000_000_000, true)];

    [ConfigRange(1000, 3600000, DecimalPlaces = 0, Increment = 1000)]
    public int TriggerTimeoutMs { get; set; } = 15000;

    /// <summary>测试结果 NG 后的自动重测次数（0 = 不重测，最多 10 次）。</summary>
    [ConfigRange(0, 10, DecimalPlaces = 0, Increment = 1)]
    public int NgRetryCount { get; set; } = 2;

    /// <summary>显示单位（Ω / kΩ / MΩ / GΩ / TΩ）；仪表返回 Ω，按此单位换算后展示/计算/保存/上传。</summary>
    public string DisplayUnit { get; set; } = InsulationResistanceUnits.Default;

    public Th2690ProfileSettings Th2690 { get; set; } = new();
}

public sealed class InsulationResistanceChannelConfig
{
    public int ChannelId { get; set; }
    public string Label { get; set; } = string.Empty;
    /// <summary>OK 判定范围字符串，格式同框架 RangeCollection（如 [1000000,1000000000000]）。</summary>
    public string RangeText { get; set; } = string.Empty;
    // 兼容旧档案与结果展示：RangeText 为空时回退到上下限。
    public double? LowerLimit { get; set; }
    public double? UpperLimit { get; set; }

    /// <summary>线性校正比例系数 K：最终值 = 换算后读数 × K + B。</summary>
    public double CorrectionK { get; set; } = 1;

    /// <summary>线性校正偏移量 B。</summary>
    public double CorrectionB { get; set; }
    public bool Enabled { get; set; }
}
