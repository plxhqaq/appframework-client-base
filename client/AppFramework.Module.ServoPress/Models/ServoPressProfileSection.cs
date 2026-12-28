// ============================================================================
//  文件：ServoPressProfileSection.cs
//  说明：伺服压机档案段（随档案走）。
//        · Steps：步序列表（确认最多 64 步，每步 50 寄存器）；
//        · RangeSyncBindings：软件数据链输出节点 ↔ 步序压力范围的显式同步映射
//          （全部由用户在界面显式维护，不自动/默认绑定、不静默同步）；
//        · 序列号规则复用 TestProfile.CodeRule；SerialNumberPattern 保留给旧档案/面板；
//        · 判定优先级：压机侧结果优先，压机 OK 才使用软件数据链范围判定（见 ServoPressResultEvaluator）。
// ============================================================================

using AppFramework.Core.Config.Model;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.ServoPress.Models;

/// <summary>步序压力范围 ↔ 数据链输出范围同步绑定。</summary>
public sealed record PressureRangeSyncBinding
{
    public const string TargetMaxPressure = "MaxPressure";
    public const string TargetFinalPressure = "FinalPressure";

    /// <summary>数据链输出节点 Id（TestProfile.DataGraph 内）。</summary>
    public string OutputNodeId { get; set; } = string.Empty;

    /// <summary>步序序号（1..64）。</summary>
    public int StepNumber { get; set; }

    /// <summary>目标输入源：MaxPressure / FinalPressure。</summary>
    public string Target { get; set; } = TargetMaxPressure;
}

/// <summary>伺服压机档案段。</summary>
public sealed class ServoPressProfileSection : IModuleProfileSection
{
    public const int MaxSteps = 64;

    public string ModuleId { get; set; } = "ServoPress";

    /// <summary>步序列表（按 StepSortNumber 升序）。</summary>
    public List<ServoPressStep> Steps { get; set; } = [];

    /// <summary>范围同步绑定（由用户在界面显式添加/维护，不自动建立）。</summary>
    public List<PressureRangeSyncBinding> RangeSyncBindings { get; set; } = [];

    /// <summary>整轮测试超时（秒）。</summary>
    [ConfigRange(30, 3600, DecimalPlaces = 0, Increment = 1)]
    public int OverallTimeoutSeconds { get; set; } = 300;

    /// <summary>条码校验规则（旧字段；优先使用 TestProfile.CodeRule）。</summary>
    public string SerialNumberPattern { get; set; } = string.Empty;

    /// <summary>有效步序快照：序号 ≥1 且指令模式非“不启用”，按序号升序。</summary>
    public IReadOnlyList<ServoPressStep> ActiveSteps =>
        [.. Steps
            .Where(s => s.StepSortNumber >= 1 && s.StepInstructioMode != (int)ServoStepInstructionMode.Disable)
            .OrderBy(s => s.StepSortNumber)];

    /// <summary>全部步序（含不启用）按序号升序。</summary>
    public IReadOnlyList<ServoPressStep> OrderedSteps =>
        [.. Steps.Where(s => s.StepSortNumber >= 1).OrderBy(s => s.StepSortNumber)];

    /// <summary>重排步序序号为 1..N 连续（编辑列表增删/移动后调用；顺序即 H 区地址）。</summary>
    public void RenumberSteps()
    {
        List<ServoPressStep> ordered = [.. Steps.OrderBy(s => s.StepSortNumber)];
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].StepSortNumber = i + 1;
        }

        Steps = ordered;
        foreach (PressureRangeSyncBinding binding in RangeSyncBindings)
        {
            binding.StepNumber = Math.Clamp(binding.StepNumber, 1, Math.Max(1, ordered.Count));
        }
    }

    /// <summary>
    /// 校验步序集合与范围同步绑定（StepFieldRules 的必填/范围校验 + 首步/末步/编号规则）。
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (Steps.Count == 0)
        {
            errors.Add("档案至少需要 1 个步序");
            return errors;
        }

        if (Steps.Count > MaxSteps)
        {
            errors.Add($"步序数量 {Steps.Count} 超过上限 {MaxSteps}");
        }

        IReadOnlyList<ServoPressStep> active = ActiveSteps;
        if (active.Count == 0)
        {
            errors.Add("至少需要 1 个启用（指令模式非“不启用”）的步序");
            return errors;
        }

        IReadOnlyList<ServoPressStep> ordered = OrderedSteps;
        for (int i = 0; i < ordered.Count; i++)
        {
            ServoPressStep step = ordered[i];
            int expected = i + 1;
            if (step.StepSortNumber != expected)
            {
                errors.Add($"步序序号必须从 1 连续排列（发现第 {i + 1} 项序号为 {step.StepSortNumber}）");
            }

            ValidateStepFields(step, errors);
        }

        ServoPressStep first = ordered[0];
        if (first.StepTriggerConditions != (int)ServoStepTriggerCondition.StartSignalTrigger)
        {
            errors.Add($"第 1 步（{first.EnsureName(1)}）触发条件必须为“启动运行信号触发”");
        }

        ServoPressStep last = active[^1];
        if (last.StepInstructioMode is not ((int)ServoStepInstructionMode.EndToOriginal or (int)ServoStepInstructionMode.EndToTargetLocation))
        {
            errors.Add($"最后一条生效步序（{last.EnsureName(last.StepSortNumber)}）必须为“END-寻原”或“END-回到指定位置”");
        }

        foreach (PressureRangeSyncBinding binding in RangeSyncBindings)
        {
            if (binding.StepNumber < 1 || binding.StepNumber > ordered.Count)
            {
                errors.Add($"范围同步绑定的步序 {binding.StepNumber} 不存在");
            }

            if (binding.Target is not (PressureRangeSyncBinding.TargetMaxPressure or PressureRangeSyncBinding.TargetFinalPressure))
            {
                errors.Add($"范围同步绑定的目标输入源非法：{binding.Target}");
            }
        }

        return errors;
    }

    private static void ValidateStepFields(ServoPressStep step, List<string> errors)
    {
        string label = $"步序 {step.StepSortNumber}（{step.EnsureName(step.StepSortNumber)}）";
        int mode = step.StepInstructioMode;
        int completion = step.StepCompletionConditions;
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(mode, completion);

        if (step.StepTriggerConditions is < 0 or > 2)
        {
            errors.Add($"{label} 触发条件非法：{step.StepTriggerConditions}");
        }

        if (mode is < 0 or > 6)
        {
            errors.Add($"{label} 指令模式非法：{mode}");
            return;
        }

        if (matrix.Completion && completion is < 0 or > 2)
        {
            errors.Add($"{label} 完成条件非法：{completion}");
        }

        if (step.StepCompletionOutputSignal is < 0 or > 8)
        {
            errors.Add($"{label} 完成输出信号超出 0..8");
        }

        if (step.StepPositiosMin > step.StepPositiosMax)
        {
            errors.Add($"{label} 位置最小值大于最大值");
        }

        if (step.StepPressureMin > step.StepPressureMax)
        {
            errors.Add($"{label} 压力最小值大于最大值");
        }

        if (matrix.Speed && step.StepSpeedLimit is < 1 or > 65535)
        {
            errors.Add($"{label} 速度超出 1..65535");
        }

        if (matrix.Acceleration && step.StepAccelerationTime < 1)
        {
            errors.Add($"{label} 加速时间必须 ≥1ms");
        }

        if (matrix.Deceleration && step.StepDecelerationTime < 1)
        {
            errors.Add($"{label} 减速时间必须 ≥1ms");
        }

        if (matrix.Time && step.TimeTotalMs == 0)
        {
            errors.Add($"{label} 当前模式需要设置保压/等待时间（>0）");
        }

        if (matrix.TargetPressure && step.StepTargetPressure <= 0)
        {
            errors.Add($"{label} 目标压力必须 >0");
        }
    }
}
