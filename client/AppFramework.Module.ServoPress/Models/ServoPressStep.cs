// ============================================================================
//  文件：ServoPressStep.cs
//  说明：伺服压机步序模型（档案段 H0/H1/H2 任务区，一步 50 个寄存器）。
//        字段与《XINJE HPF 伺服压机参数表》一一对应：
//        32 位字段占 2 个寄存器（+11/+12、+40/+41 …），16 位字段占 1 个。
//        StepName 为显示名（写 PLC 前的步序名，用于主页步序列表与上传项名前缀）。
//        PLC 步序最多 64 步（H0-00 ~ H2-49，基址 36864 + (序号-1)*50）。
//        哪些字段在当前指令模式下真正生效，见同目录 ServoPressStepFieldRules（矩阵源自
//        参数表 H0 区「功能参数说明」列）；本模型仍全字段下发，矩阵只驱动编辑页显隐。
// ============================================================================

using AppFramework.Core.Config.Model;

namespace AppFramework.Module.ServoPress.Models;

/// <summary>
/// 单个步序（PLC 任务区一段）。序号 1..<see cref="MaxSteps"/>，越界强制裁剪。
/// </summary>
public sealed class ServoPressStep
{
    /// <summary>PLC 允许的最大步序数（H 区 3 段 × 每段 64 个寄存器组）</summary>
    public const int MaxSteps = 64;

    /// <summary>步序名（显示用，不写 PLC；默认「步序N」）</summary>
    public string StepName { get; set; } = string.Empty;

    private int _stepSortNumber = 1;

    /// <summary>步序序号（1..64，即 PLC 的 H 区任务序号，同时决定基址）</summary>
    public int StepSortNumber
    {
        get => _stepSortNumber;
        set => _stepSortNumber = Math.Clamp(value, 1, MaxSteps);
    }

    /// <summary>触发条件（H+0；见 <see cref="ServoStepTriggerCondition"/>）</summary>
    public int StepTriggerConditions { get; set; }

    /// <summary>指令模式（H+1；见 <see cref="ServoStepInstructionMode"/>）</summary>
    public int StepInstructioMode { get; set; }

    /// <summary>完成条件（H+2；见 <see cref="ServoStepCompletionCondition"/>）</summary>
    public int StepCompletionConditions { get; set; }

    /// <summary>完成输出信号（H+8；SO0..SO7）</summary>
    public int StepCompletionOutputSignal { get; set; }

    /// <summary>光幕信号使能（H+9；0=不启用，1=启用）</summary>
    public int StepLightCurtainSignalEnable { get; set; } = 1;

    /// <summary>位置模式（H+10；0=绝对，1=相对）</summary>
    public int StepPositiosMode { get; set; }

    /// <summary>目标位置（H+11/+12，32 位；寄存器 0.01mm 定点，界面 mm）</summary>
    public int StepTargetPositios { get; set; }

    /// <summary>速度/速度限制（H+15；寄存器 0.1mm/s）</summary>
    public int StepSpeedLimit { get; set; } = 100;

    /// <summary>加速时间（H+16；ms）</summary>
    public int StepAccelerationTime { get; set; } = 50;

    /// <summary>减速时间（H+17；ms）</summary>
    public int StepDecelerationTime { get; set; } = 50;

    /// <summary>目标压力（H+20/+21，32 位）</summary>
    public int StepTargetPressure { get; set; }

    /// <summary>PID 比例增益（H+22）</summary>
    public int StepPidProportionalGain { get; set; } = 50;

    /// <summary>PID 积分增益（H+23）</summary>
    public int StepPidIntegralGain { get; set; } = 50;

    /// <summary>PID 微分增益（H+24）</summary>
    public int StepPidDifferentialGain { get; set; } = 0;

    /// <summary>PID 系数（H+26）</summary>
    public int StepPidCoefficient { get; set; } = 100;

    /// <summary>保压/等待时间——小时（H+36）</summary>
    public int StepTimeHours { get; set; }

    /// <summary>保压/等待时间——分（H+37，0..59）</summary>
    public int StepTimeMinutes { get; set; }

    /// <summary>保压/等待时间——秒（H+38，0..59）</summary>
    public int StepTimeSeconds { get; set; }

    /// <summary>保压/等待时间——毫秒（H+39，0..999）</summary>
    public int StepTimeMilliseconds { get; set; }

    /// <summary>保压/等待时间的直觉显示（主页步序列宽放不下 HH:MM:SS.mmm 全长格式）</summary>
    public string TimeDisplayText => FormatTimeDisplay(TimeTotalMs);

    /// <summary>时长直觉格式：10 分钟内显示秒（0.1s 精度、整秒不带小数），1 小时内显示「分:秒」，更长按「时:分:秒」。</summary>
    public static string FormatTimeDisplay(int totalMs) => totalMs switch
    {
        < 600_000 => $"{totalMs / 1000.0:0.#} s",
        < 3_600_000 => $"{totalMs / 60_000}:{totalMs % 60_000 / 1000:00}",
        _ => $"{totalMs / 3_600_000}:{totalMs % 3_600_000 / 60_000:00}:{totalMs % 60_000 / 1000:00}",
    };

    /// <summary>判定位置下限（H+40/+41，32 位；寄存器 0.01mm）</summary>
    public int StepPositiosMin { get; set; }

    /// <summary>判定位置上限（H+42/+43，32 位；寄存器 0.01mm；默认 999999 = 不限）</summary>
    public int StepPositiosMax { get; set; } = 999999;

    /// <summary>判定压力下限（H+44/+45，32 位；默认 -10 = 不限）</summary>
    public int StepPressureMin { get; set; } = -10;

    /// <summary>判定压力上限（H+46/+47，32 位；默认 999999 = 不限）</summary>
    public int StepPressureMax { get; set; } = 999999;

    /// <summary>目标位置（mm 显示值 = 寄存器 0.01mm / 100）。</summary>
    public double TargetPositionMm => StepTargetPositios / 100.0;

    /// <summary>速度/速度限制（mm/s 显示值 = 寄存器 0.1mm/s / 10）。</summary>
    public double SpeedMmPerSec => StepSpeedLimit / 10.0;

    /// <summary>位置下限/上限（mm）。</summary>
    public double PositionMinMm => StepPositiosMin / 100.0;
    public double PositionMaxMm => StepPositiosMax / 100.0;

    /// <summary>取当前生效模式的步序字段值；未知字段抛异常。</summary>
    public long GetStepFieldValue(int offset) => offset switch
    {
        0 => StepTriggerConditions,
        1 => StepInstructioMode,
        2 => StepCompletionConditions,
        8 => StepCompletionOutputSignal,
        9 => StepLightCurtainSignalEnable,
        10 => StepPositiosMode,
        11 => StepTargetPositios,
        15 => StepSpeedLimit,
        16 => StepAccelerationTime,
        17 => StepDecelerationTime,
        20 => StepTargetPressure,
        22 => StepPidProportionalGain,
        23 => StepPidIntegralGain,
        24 => StepPidDifferentialGain,
        26 => StepPidCoefficient,
        36 => StepTimeHours,
        37 => StepTimeMinutes,
        38 => StepTimeSeconds,
        39 => StepTimeMilliseconds,
        40 => StepPositiosMin,
        42 => StepPositiosMax,
        44 => StepPressureMin,
        46 => StepPressureMax,
        _ => throw new KeyNotFoundException($"未知步序字段偏移：{offset}")
    };

    /// <summary>按字段偏移写入步序字段值。</summary>
    public void SetStepFieldValue(int offset, int value)
    {
        switch (offset)
        {
            case 0: StepTriggerConditions = value; break;
            case 1: StepInstructioMode = value; break;
            case 2: StepCompletionConditions = value; break;
            case 8: StepCompletionOutputSignal = value; break;
            case 9: StepLightCurtainSignalEnable = value; break;
            case 10: StepPositiosMode = value; break;
            case 11: StepTargetPositios = value; break;
            case 15: StepSpeedLimit = Math.Clamp(value, 1, 65535); break;
            case 16: StepAccelerationTime = Math.Clamp(value, 1, 65535); break;
            case 17: StepDecelerationTime = Math.Clamp(value, 1, 65535); break;
            case 20: StepTargetPressure = value; break;
            case 22: StepPidProportionalGain = Math.Clamp(value, 0, 65535); break;
            case 23: StepPidIntegralGain = Math.Clamp(value, 0, 65535); break;
            case 24: StepPidDifferentialGain = Math.Clamp(value, 0, 65535); break;
            case 26: StepPidCoefficient = Math.Clamp(value, 0, 65535); break;
            case 36: StepTimeHours = Math.Clamp(value, 0, 65535); break;
            case 37: StepTimeMinutes = Math.Clamp(value, 0, 59); break;
            case 38: StepTimeSeconds = Math.Clamp(value, 0, 59); break;
            case 39: StepTimeMilliseconds = Math.Clamp(value, 0, 999); break;
            case 40: StepPositiosMin = value; break;
            case 42: StepPositiosMax = value; break;
            case 44: StepPressureMin = value; break;
            case 46: StepPressureMax = value; break;
            default: throw new KeyNotFoundException($"未知步序字段偏移：{offset}");
        }
    }

    /// <summary>步序耗时（小时:分:秒.毫秒）总毫秒数</summary>
    public int TimeTotalMs => (((StepTimeHours * 60) + StepTimeMinutes) * 60 + StepTimeSeconds) * 1000 + StepTimeMilliseconds;

    /// <summary>按「步序N」补齐缺省显示名（无名字的步序在主页/上传里也能区分）</summary>
    public string EnsureName(int index) =>
        string.IsNullOrWhiteSpace(StepName) ? $"步序{index}" : StepName.Trim();

    /// <summary>位置判定上限是否为「不限」（默认 999999 视为未设置）</summary>
    public bool HasPositionJudge => StepPositiosMax < 999999 || StepPositiosMin > 0;

    /// <summary>压力判定上限是否为「不限」（默认 -10..999999 视为未设置）</summary>
    public bool HasPressureJudge => StepPressureMax < 999999 || StepPressureMin > -10;

    /// <summary>深拷贝（步序页的复制/新增默认值用）</summary>
    public ServoPressStep Clone() => (ServoPressStep)MemberwiseClone();

    /// <summary>
    /// 把来源步的全部可编辑字段覆盖到本步（编辑弹窗「确定」时写回列表项用）。
    /// 序号由列表重排统一管理，此处刻意不覆盖 <see cref="StepSortNumber"/>：
    /// 序号即 PLC H 区任务序号与上传项名序号，改动必须由列表负责，否则会写错基址。
    /// </summary>
    public void CopyFrom(ServoPressStep source)
    {
        ArgumentNullException.ThrowIfNull(source);

        StepName = source.StepName;
        StepTriggerConditions = source.StepTriggerConditions;
        StepInstructioMode = source.StepInstructioMode;
        StepCompletionConditions = source.StepCompletionConditions;
        StepCompletionOutputSignal = source.StepCompletionOutputSignal;
        StepLightCurtainSignalEnable = source.StepLightCurtainSignalEnable;
        StepPositiosMode = source.StepPositiosMode;
        StepTargetPositios = source.StepTargetPositios;
        StepSpeedLimit = source.StepSpeedLimit;
        StepAccelerationTime = source.StepAccelerationTime;
        StepDecelerationTime = source.StepDecelerationTime;
        StepTargetPressure = source.StepTargetPressure;
        StepPidProportionalGain = source.StepPidProportionalGain;
        StepPidIntegralGain = source.StepPidIntegralGain;
        StepPidDifferentialGain = source.StepPidDifferentialGain;
        StepPidCoefficient = source.StepPidCoefficient;
        StepTimeHours = source.StepTimeHours;
        StepTimeMinutes = source.StepTimeMinutes;
        StepTimeSeconds = source.StepTimeSeconds;
        StepTimeMilliseconds = source.StepTimeMilliseconds;
        StepPositiosMin = source.StepPositiosMin;
        StepPositiosMax = source.StepPositiosMax;
        StepPressureMin = source.StepPressureMin;
        StepPressureMax = source.StepPressureMax;
    }
}
