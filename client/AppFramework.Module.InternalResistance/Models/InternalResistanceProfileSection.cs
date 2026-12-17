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

    /// <summary>检测点（旧程序 Detectionpoint；非空时通道显示标签形如 1(2)，支持分号分段由现场约定填写）。</summary>
    public string DetectionPoint { get; set; } = string.Empty;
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
}
