using AppFramework.Core.Config.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.InternalResistance.Models;

/// <summary>内腔电阻模块档案段（通道限值/比较器/触发超时）。</summary>
public sealed class InternalResistanceProfileSection : IModuleProfileSection
{
    public string ModuleId { get; set; } = InternalResistanceContext.ModuleIdValue;

    /// <summary>比较器模式：ATOL 绝对值 / PTOL 百分比 / ABS 绝对偏差</summary>
    public string ComparatorMode { get; set; } = "ABS";

    /// <summary>仪表比较器开关（默认关闭）；仅影响仪表返回格式与是否把通道首段限值写入仪表显示，判定始终由软件执行。</summary>
    public bool ComparatorEnabled { get; set; }

    /// <summary>显示单位（固定档位：Ω / mΩ / kΩ / MΩ）；仪表返回 Ω，按此单位换算后展示/计算/保存/上传。</summary>
    public string DisplayUnit { get; set; } = InternalResistanceUnits.Default;

    /// <summary>测试前切换为扫描模式（SYST:MEASMODE SCAN）</summary>
    public bool ForceScanMode { get; set; } = true;

    [ConfigRange(1000, 120000, DecimalPlaces = 0, Increment = 1000)]
    public int TriggerTimeoutMs { get; set; } = 15000;

    /// <summary>测试结果 NG 后的自动重测次数（0 = 不重测，最多 10 次）。</summary>
    [ConfigRange(0, 10, DecimalPlaces = 0, Increment = 1)]
    public int NgRetryCount { get; set; } = 2;

    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 16;

    public List<InternalResistanceChannelConfig> Channels { get; set; } = CreateDefaultChannels(16);

    public static List<InternalResistanceChannelConfig> CreateDefaultChannels(int count) =>
        [.. Enumerable.Range(1, count).Select(id => new InternalResistanceChannelConfig
        {
            ChannelId = id,
            Label = $"CH{id}",
            RangeText = "[0,1000]",
            LowerLimit = 0,
            UpperLimit = 1000,
            Enabled = true
        })];
}

/// <summary>单个测量通道的档案配置。</summary>
public sealed class InternalResistanceChannelConfig
{
    public int ChannelId { get; set; }
    public string Label { get; set; } = string.Empty;
    public double? LowerLimit { get; set; } = 0;
    public double? UpperLimit { get; set; } = 1000;
    /// <summary>OK 判定范围字符串，格式同框架 RangeCollection（如 [0,1000]；支持分号分段）。</summary>
    public string RangeText { get; set; } = "[0,1000]";

    /// <summary>线性校正比例系数 K：最终值 = |读数| × K + B。</summary>
    public double CorrectionK { get; set; } = 1;

    /// <summary>线性校正偏移量 B。</summary>
    public double CorrectionB { get; set; }

    public bool Enabled { get; set; }

    public bool IsInRange(double value)
    {
        if (!string.IsNullOrWhiteSpace(RangeText))
        {
            RangeCollection range = RangeCollection.Parse(RangeText);
            if (!range.IsEmpty) return range.IsInRange(value);
        }
        return (LowerLimit is not { } lower || value >= lower)
            && (UpperLimit is not { } upper || value <= upper);
    }

    public (double? Lower, double? Upper) GetDisplayLimits()
    {
        if (!string.IsNullOrWhiteSpace(RangeText))
        {
            RangeCollection range = RangeCollection.Parse(RangeText);
            if (!range.IsEmpty)
            {
                return range.Segments.Count == 1
                    ? (range.Segments[0].Low, range.Segments[0].High)
                    : (null, null);
            }
        }
        return (LowerLimit, UpperLimit);
    }

    /// <summary>通道首段限值（优先范围串第一段，否则回落 legacy 上下限），用于开启比较器时写入仪表显示。</summary>
    public (double Low, double High)? GetFirstRangeLimits()
    {
        if (!string.IsNullOrWhiteSpace(RangeText))
        {
            RangeCollection range = RangeCollection.Parse(RangeText);
            if (!range.IsEmpty)
            {
                RangeSegment first = range.Segments[0];
                if (double.IsFinite(first.Low) && double.IsFinite(first.High))
                {
                    return (first.Low, first.High);
                }
            }
        }

        return LowerLimit is { } lower && UpperLimit is { } upper
            && double.IsFinite(lower) && double.IsFinite(upper)
            ? (lower, upper)
            : null;
    }
}
