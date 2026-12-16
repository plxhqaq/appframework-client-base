using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>TH2690 绝缘测试参数；只开放手册已确认的命令与取值。</summary>
public sealed class Th2690ProfileSettings
{
    [ConfigRange(0.001, 1000, DecimalPlaces = 3, Increment = 1)]
    public double SourceVoltageV { get; set; } = 5;

    [ConfigRange(1, 2, DecimalPlaces = 0, Increment = 1)]
    public int SourceRange { get; set; } = 1;

    public Th2690TestSpeed TestSpeed { get; set; } = Th2690TestSpeed.Slow;

    [ConfigRange(1, 11, DecimalPlaces = 0, Increment = 1)]
    public int ResistanceRange { get; set; } = 1;

    public Th2690ResistanceCalculationMode CalculationMode { get; set; } = Th2690ResistanceCalculationMode.MeasuredVoltage;
    public Th2690GroundMode GroundMode { get; set; } = Th2690GroundMode.Common;
    public Th2690SourceOffState SourceOffState { get; set; } = Th2690SourceOffState.HighImpedance;
    public Th2690CurrentLimitResistor CurrentLimitResistor { get; set; } = Th2690CurrentLimitResistor.High20M;

    [ConfigRange(0, 3600, DecimalPlaces = 3, Increment = 0.1)]
    public double TriggerDelaySeconds { get; set; }

    [ConfigRange(0, 3600, DecimalPlaces = 3, Increment = 0.1)]
    public double SourceStartDelaySeconds { get; set; }

    /// <summary>源量程为 2（0~1000V）时必须为 true：超过 ±21V 必须硬件联锁。</summary>
    public bool InterlockConfirmed { get; set; }

    public Th2690SamplingMode SamplingMode { get; set; } = Th2690SamplingMode.ByDuration;

    [ConfigRange(1, 10000, DecimalPlaces = 0, Increment = 1)]
    public int SampleCount { get; set; } = 5;

    [ConfigRange(1, 3600, DecimalPlaces = 1, Increment = 0.5)]
    public double SamplingDurationSeconds { get; set; } = 5;

    [ConfigRange(1, 3600, DecimalPlaces = 1, Increment = 0.5)]
    public double SamplingIntervalSeconds { get; set; } = 1;

    public Th2690AggregationMode Aggregation { get; set; } = Th2690AggregationMode.Average;

    public InsulationCorrectionMode CorrectionMode { get; set; } = InsulationCorrectionMode.None;

    [ConfigRange(-1000000, 1000000, DecimalPlaces = 6, Increment = 0.1)]
    public double CorrectionK { get; set; } = 1;

    [ConfigRange(-1000000000000, 1000000000000, DecimalPlaces = 6, Increment = 0.1)]
    public double CorrectionB { get; set; }
}

public enum Th2690TestSpeed { Fast, Mid, Slow }
public enum Th2690ResistanceCalculationMode { MeasuredVoltage, SourceVoltage }
public enum Th2690GroundMode { Common, Float }
public enum Th2690SourceOffState { HighImpedance, Normal, Zero }
public enum Th2690CurrentLimitResistor { Zero, High20M }
public enum Th2690SamplingMode { ByCount, ByDuration }
public enum Th2690AggregationMode { Max, Min, Average, Median }
public enum InsulationCorrectionMode { None, Offset, Scale, Linear }
