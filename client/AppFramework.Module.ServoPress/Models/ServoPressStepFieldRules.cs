// ============================================================================
//  文件：ServoPressStepFieldRules.cs
//  说明：步序「指令模式 × 完成条件 → 生效参数」矩阵的唯一事实源（逻辑层）。
//        判据逐格来自《XINJE HPF 伺服专机（伺服压机）参数表 250901》工作表「任务参数」
//        H0-00~H0-49 的「功能参数说明」列（原文措辞「该参数仅在以下模式生效！」），
//        并与老程序 EditStepView.EnableUIControls() 的显隐分支互证一致：
//          H0-10/11 目标位置     ：位置模式 / 压力模式-位置到达 / 速度模式-位置到达 / END-回到指定位置
//          H0-15    速度         ：位置模式(下压) / 压力模式(限制) / 速度模式(下压) / END-回到指定位置(回退)
//          H0-16    加速时间     ：仅位置模式、速度模式
//          H0-17    减速时间     ：仅位置模式
//          H0-20    目标压力     ：压力模式 / 速度模式-压力到达
//          H0-22..26 PID         ：仅压力模式
//          H0-36..39 时间        ：压力模式-时间到达(PID保压) / 压力模式-位置到达(恒压限制) / 等待模式(锁轴等待)
//          H0-02    完成条件     ：文档只在压力/速度模式下给出取值语义，其余模式不生效
//        文档未标生效限制的字段（H0-00 触发条件、H0-08 完成输出信号、H0-09 光幕、
//        H0-40..47 判定上下限）为常显项，不进本矩阵，由视图直接显示。
//        边界：矩阵只驱动 UI 显隐与提示，参数下发仍按 H 区全字段写入（与老程序一致），
//        切模式不清零、不回写默认值；保留地址（说明列为空）与这里无关。
// ============================================================================

namespace AppFramework.Module.ServoPress.Models;

/// <summary>
/// 步序参数生效判据：显隐位图 + 随模式变化的标签/选项资源键 + 缺省值告警判据。
/// 一切判据集中于此，视图与 ViewModel 只做取词与绑定，不再各写一份模式分支。
/// </summary>
public static class ServoPressStepFieldRules
{
    /// <summary>某「指令模式 × 完成条件」组合下，哪些参数真正生效（true = 生效并应显示）。</summary>
    /// <param name="Completion">H+2 完成条件是否生效（仅压力/速度模式）</param>
    /// <param name="PositionAndMode">H+10 位置模式 + H+11/12 目标位置是否生效</param>
    /// <param name="Speed">H+15 速度（下压/限制/回退）是否生效</param>
    /// <param name="Acceleration">H+16 加速时间是否生效</param>
    /// <param name="Deceleration">H+17 减速时间是否生效</param>
    /// <param name="TargetPressure">H+20/21 目标压力是否生效</param>
    /// <param name="Pid">H+22/23/24/26 PID 增益与系数是否生效</param>
    /// <param name="Time">H+36..39 时间（保压/限制/等待）是否生效</param>
    public readonly record struct Matrix(
        bool Completion,
        bool PositionAndMode,
        bool Speed,
        bool Acceleration,
        bool Deceleration,
        bool TargetPressure,
        bool Pid,
        bool Time);

    /// <summary>
    /// 按指令模式与完成条件取生效位图（入参为 PLC 寄存器原值，越界按「不启用」处理）。
    /// </summary>
    public static Matrix Resolve(int instructionMode, int completionCondition)
    {
        ServoStepCompletionCondition completion = (ServoStepCompletionCondition)completionCondition;

        return (ServoStepInstructionMode)instructionMode switch
        {
            // 位置模式：位置 + 速度 + 加减速；完成条件与压力/PID/时间均不生效
            ServoStepInstructionMode.PositionMode => new Matrix(
                Completion: false,
                PositionAndMode: true,
                Speed: true,
                Acceleration: true,
                Deceleration: true,
                TargetPressure: false,
                Pid: false,
                Time: false),

            // 压力模式：速度限制 + 目标压力 + PID 恒生效；位置项与时间随完成条件分流
            ServoStepInstructionMode.PressureMode => new Matrix(
                Completion: true,
                PositionAndMode: completion == ServoStepCompletionCondition.ReachTheTargetPosition,
                Speed: true,
                Acceleration: false,
                Deceleration: false,
                TargetPressure: true,
                Pid: true,
                // 位置到达 = 恒压限制时间；时间到达 = PID 保压时间；外部信号不生效
                Time: completion is ServoStepCompletionCondition.ReachTheTargetPosition
                    or ServoStepCompletionCondition.ReachTheTimeOrReachThePressure),

            // 速度模式：下压速度 + 加速；完成条件二选一地带来目标位置或目标压力，无时间
            ServoStepInstructionMode.SpeedMode => new Matrix(
                Completion: true,
                PositionAndMode: completion == ServoStepCompletionCondition.ReachTheTargetPosition,
                Speed: true,
                Acceleration: true,
                Deceleration: false,
                TargetPressure: completion == ServoStepCompletionCondition.ReachTheTimeOrReachThePressure,
                Pid: false,
                Time: false),

            // 等待模式：只有锁轴等待时间
            ServoStepInstructionMode.WaitMode => new Matrix(
                Completion: false,
                PositionAndMode: false,
                Speed: false,
                Acceleration: false,
                Deceleration: false,
                TargetPressure: false,
                Pid: false,
                Time: true),

            // END-回到指定位置：回退速度 + 回退目标位置
            ServoStepInstructionMode.EndToTargetLocation => new Matrix(
                Completion: false,
                PositionAndMode: true,
                Speed: true,
                Acceleration: false,
                Deceleration: false,
                TargetPressure: false,
                Pid: false,
                Time: false),

            // 不启用 / END-寻原：除常显项外无生效参数
            _ => default,
        };
    }

    /// <summary>
    /// H+15 速度字段标签资源键（文档给同一寄存器在三种语义下取了不同名字）：
    /// 压力模式 = 速度限制，END-回到指定位置 = 回退速度，其余（位置/速度模式）= 下压速度。
    /// </summary>
    public static string SpeedLabelKey(int instructionMode) =>
        (ServoStepInstructionMode)instructionMode switch
        {
            ServoStepInstructionMode.PressureMode => "SP_Fld_SpeedLimit",
            ServoStepInstructionMode.EndToTargetLocation => "SP_Fld_BackSpeed",
            _ => "SP_Fld_DownSpeed",
        };

    /// <summary>
    /// H+36..39 时间字段标签资源键：等待模式 = 锁轴等待时间，
    /// 压力模式-位置到达 = 恒压限制时间，压力模式-时间到达 = PID 保压时间；
    /// 其余组合（时间本就不生效，视图已折叠）回退通用键，不借压力模式的语义取名。
    /// </summary>
    public static string TimeLabelKey(int instructionMode, int completionCondition)
    {
        if ((ServoStepInstructionMode)instructionMode == ServoStepInstructionMode.WaitMode)
        {
            return "SP_Fld_ShaftWaitTime";
        }

        if ((ServoStepInstructionMode)instructionMode != ServoStepInstructionMode.PressureMode)
        {
            return "SP_Fld_Time";
        }

        return (ServoStepCompletionCondition)completionCondition switch
        {
            ServoStepCompletionCondition.ReachTheTargetPosition => "SP_Fld_HoldLimitTime",
            ServoStepCompletionCondition.ReachTheTimeOrReachThePressure => "SP_Fld_PidHoldTime",
            _ => "SP_Fld_Time",
        };
    }

    /// <summary>
    /// H+2 完成条件第 value 项的显示文字资源键：值 2 在压力下是「时间到达」、在速度下是「压力到达」
    /// （同名寄存器、两种语义），其余取值沿用通用枚举键。
    /// </summary>
    public static string CompletionOptionKey(int instructionMode, int value)
    {
        if (value == (int)ServoStepCompletionCondition.ReachTheTimeOrReachThePressure)
        {
            return (ServoStepInstructionMode)instructionMode switch
            {
                ServoStepInstructionMode.PressureMode => "SP_Enum_Complete_TimeReached",
                ServoStepInstructionMode.SpeedMode => "SP_Enum_Complete_PressureReached",
                _ => "SP_Enum_Complete_TimeOrPressure",
            };
        }

        return (ServoStepCompletionCondition)value switch
        {
            ServoStepCompletionCondition.ExternalSignalInput => "SP_Enum_Complete_External",
            _ => "SP_Enum_Complete_Position",
        };
    }

    /// <summary>指令模式的设置引导文案资源键（按模式说明「这次要设哪几项、按什么顺序」）。</summary>
    public static string ModeGuideKey(int instructionMode) =>
        (ServoStepInstructionMode)instructionMode switch
        {
            ServoStepInstructionMode.PositionMode => "SP_Guide_Mode_Position",
            ServoStepInstructionMode.PressureMode => "SP_Guide_Mode_Pressure",
            ServoStepInstructionMode.SpeedMode => "SP_Guide_Mode_Speed",
            ServoStepInstructionMode.WaitMode => "SP_Guide_Mode_Wait",
            ServoStepInstructionMode.EndToOriginal => "SP_Guide_Mode_EndOrigin",
            ServoStepInstructionMode.EndToTargetLocation => "SP_Guide_Mode_EndTarget",
            _ => "SP_Guide_Mode_Disable",
        };

    /// <summary>
    /// 生效项仍停留在缺省值时的首个告警资源键（只提示、不阻断确定）；全部合理时返回 <see langword="null"/>。
    /// 判据只覆盖当前模式「生效」的参数，避免折叠项反过来刷屏提示。
    /// </summary>
    public static string? FirstRequiredWarningKey(Matrix matrix, ServoPressStep step)
    {
        if (matrix.Speed && step.StepSpeedLimit <= 0)
        {
            return "SP_Warn_SpeedDefault";
        }

        if (matrix.TargetPressure && step.StepTargetPressure <= 0)
        {
            return "SP_Warn_TargetPressureDefault";
        }

        if (matrix.PositionAndMode && step.StepTargetPositios == 0)
        {
            return "SP_Warn_TargetPosDefault";
        }

        if (matrix.Time && step.TimeTotalMs == 0)
        {
            return "SP_Warn_TimeDefault";
        }

        if (matrix.Pid
            && step.StepPidProportionalGain == 0
            && step.StepPidIntegralGain == 0
            && step.StepPidDifferentialGain == 0
            && step.StepPidCoefficient == 0)
        {
            return "SP_Warn_PidDefault";
        }

        return null;
    }
}
