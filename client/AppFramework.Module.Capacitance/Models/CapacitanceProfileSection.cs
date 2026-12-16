using AppFramework.Core.Config.Model;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.Capacitance.Models;

/// <summary>电容工位档案段：按 LCR SCPI 手册结构化全部测量参数，不再保存自由命令文本。</summary>
public sealed class CapacitanceProfileSection : IModuleProfileSection
{
    public string ModuleId { get; set; } = "Capacitance";

    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 1;

    public List<CapacitanceChannelConfig> Channels { get; set; } = [CapacitanceDefinition.Channel(1, 1e-9, 1e-3, true)];

    [ConfigRange(1000, 120000, DecimalPlaces = 0, Increment = 1000)]
    public int TriggerTimeoutMs { get; set; } = 5000;

    /// <summary>测试结果 NG 后的自动重测次数（0 = 不重测，最多 10 次）。</summary>
    [ConfigRange(0, 10, DecimalPlaces = 0, Increment = 1)]
    public int NgRetryCount { get; set; } = 2;

    public double Compensation { get; set; }

    /// <summary>测试频率，手册范围 20Hz~200kHz。</summary>
    [ConfigRange(20, 200000, DecimalPlaces = 3, Increment = 10)]
    public double FrequencyHz { get; set; } = 1000;

    /// <summary>AC 测试电压有效值，手册范围 5mV~2V。</summary>
    [ConfigRange(0.005, 2, DecimalPlaces = 3, Increment = 0.005)]
    public double AcVoltage { get; set; } = 1;

    /// <summary>FUNC:IMP 功能码，见 LcrMeasurementFunctions。</summary>
    public string MeasurementFunction { get; set; } = "CPD";

    public bool AutoRange { get; set; } = true;

    /// <summary>手动量程电阻值，必须取手册允许档位之一。</summary>
    [ConfigRange(10, 100000, DecimalPlaces = 0, Increment = 10)]
    public double ManualRangeOhm { get; set; } = 1000;

    public LcrAperture Aperture { get; set; } = LcrAperture.Medium;

    public LcrTriggerSource TriggerSource { get; set; } = LcrTriggerSource.Bus;

    public CapacitanceSamplingMode SamplingMode { get; set; } = CapacitanceSamplingMode.ByCount;

    [ConfigRange(1, 10000, DecimalPlaces = 0, Increment = 1)]
    public int SampleCount { get; set; } = 1;

    [ConfigRange(1, 3600, DecimalPlaces = 1, Increment = 0.5)]
    public double SamplingDurationSeconds { get; set; } = 5;

    [ConfigRange(1, 3600, DecimalPlaces = 1, Increment = 0.5)]
    public double SamplingIntervalSeconds { get; set; } = 1;

    public CapacitanceAggregationMode Aggregation { get; set; } = CapacitanceAggregationMode.Average;
}

public enum LcrAperture
{
    Fast,
    Medium,
    Slow
}

public enum LcrTriggerSource
{
    Internal,
    External,
    Bus,
    Hold
}

public enum CapacitanceSamplingMode { ByCount, ByDuration }

public enum CapacitanceAggregationMode { Max, Min, Average, Median }

public sealed class CapacitanceChannelConfig
{
    public int ChannelId { get; set; }
    public string Label { get; set; } = string.Empty;
    public double? LowerLimit { get; set; }
    public double? UpperLimit { get; set; }
    public string RangeText { get; set; } = string.Empty;
    public double Compensation { get; set; }

    /// <summary>线性校正比例系数 K：最终值 =（原始值 + 公共补偿 + 通道补偿）× K + B。</summary>
    public double CorrectionK { get; set; } = 1;

    /// <summary>线性校正偏移量 B。</summary>
    public double CorrectionB { get; set; }
    public bool Enabled { get; set; }
}
