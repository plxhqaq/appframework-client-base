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
    public int StepLightCurtainSignalEnable { get; set; }

    /// <summary>位置模式（H+10；0=绝对，1=相对）</summary>
    public int StepPositiosMode { get; set; }

    /// <summary>目标位置（H+11/+12，32 位；0.001mm 定点）</summary>
    public int StepTargetPositios { get; set; }

    /// <summary>速度限制（H+15）</summary>
    public int StepSpeedLimit { get; set; } = 1;

    /// <summary>加速时间（H+16）</summary>
    public int StepAccelerationTime { get; set; } = 1;

    /// <summary>减速时间（H+17）</summary>
    public int StepDecelerationTime { get; set; } = 1;

    /// <summary>目标压力（H+20/+21，32 位）</summary>
    public int StepTargetPressure { get; set; }

    /// <summary>PID 比例增益（H+22）</summary>
    public int StepPidProportionalGain { get; set; }

    /// <summary>PID 积分增益（H+23）</summary>
    public int StepPidIntegralGain { get; set; }

    /// <summary>PID 微分增益（H+24）</summary>
    public int StepPidDifferentialGain { get; set; }

    /// <summary>PID 系数（H+26）</summary>
    public int StepPidCoefficient { get; set; }

    /// <summary>保压/等待时间——小时（H+36）</summary>
    public int StepTimeHours { get; set; }

    /// <summary>保压/等待时间——分（H+37，0..59）</summary>
    public int StepTimeMinutes { get; set; }

    /// <summary>保压/等待时间——秒（H+38，0..59）</summary>
    public int StepTimeSeconds { get; set; }

    /// <summary>保压/等待时间——毫秒（H+39，0..999）</summary>
    public int StepTimeMilliseconds { get; set; }

    /// <summary>判定位置下限（H+40/+41，32 位；默认 0 = 不限）</summary>
    public int StepPositiosMin { get; set; }

    /// <summary>判定位置上限（H+42/+43，32 位；默认 999999 = 不限）</summary>
    public int StepPositiosMax { get; set; } = 999999;

    /// <summary>判定压力下限（H+44/+45，32 位；默认 -10 = 不限）</summary>
    public int StepPressureMin { get; set; } = -10;

    /// <summary>判定压力上限（H+46/+47，32 位；默认 999999 = 不限）</summary>
    public int StepPressureMax { get; set; } = 999999;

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

/// <summary>传感器校正点（G1 区，20 点 × 4 寄存器：设定压力低/高、实测压力低/高）</summary>
public sealed class ServoPressCalibrationPoint
{
    /// <summary>设定压力低端</summary>
    [ConfigRange(-32768, 32767)]
    public int SetPressureLow { get; set; }

    /// <summary>设定压力高端</summary>
    [ConfigRange(-32768, 32767)]
    public int SetPressureHigh { get; set; }

    /// <summary>实测压力低端</summary>
    [ConfigRange(-32768, 32767)]
    public int ActualPressureLow { get; set; }

    /// <summary>实测压力高端</summary>
    [ConfigRange(-32768, 32767)]
    public int ActualPressureHigh { get; set; }
}

/// <summary>位置补偿点（压力阈值 → 位置系数，10 组）</summary>
public sealed class ServoPressCompensationPoint
{
    /// <summary>压力阈值</summary>
    [ConfigRange(-32768, 32767)]
    public int PressureThreshold { get; set; }

    /// <summary>位置补偿系数（×0.001）</summary>
    [ConfigRange(-32768, 32767)]
    public int PositionCoefficient { get; set; }
}
