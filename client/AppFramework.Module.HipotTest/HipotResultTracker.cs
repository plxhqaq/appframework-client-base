// ============================================================================
//  文件：HipotResultTracker.cs
//  说明：TH9110 等待期步骤结果聚合器（纯内存、无硬件依赖，供 TestingState 使用）。
//        承载「测试是否结束」的判据（G1-7 先红后绿的护栏点，见 HipotResultTrackerTests）：
//        FETCh:AUTO=ON 时仪器只在测试结束发最终结果帧；测试中 FETCh? 返回的是当前
//        测试状态——未完成步骤字段为 "-----" 占位。故完成判据为：
//          所有已收集步骤均为终结论（非空且非全 '-'）且 DC/IR 两步齐备
//        （双保险：即便状态帧只列已完成步骤，也不会在双步仪表上早停）。
//        合并按步骤号键控；已收终结论不被后到的占位状态帧回退覆盖
//        （兜底轮询与自动返回帧可能交错到达，后到状态帧可能滞后）。
// ============================================================================

using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest;

/// <summary>
/// 测试等待期步骤结果聚合器：合并解析结果、判定测试是否结束、产出有序快照。
/// </summary>
internal sealed class HipotResultTracker
{
    /// <summary>按步骤号键控的已收结果（同一步骤后到覆盖，终结论优先）</summary>
    private readonly Dictionary<int, HipotStepResult> _stepsByNumber = new();

    /// <summary>
    /// 合并一批解析结果（自动返回帧与 FETCh? 兜底轮询的产物均经此入口）。
    /// 合并规则：同步骤号后到者覆盖，但当已收结论为终结论、后到者为占位（"-----"）时
    /// 保留终结论——状态帧可能滞后于终帧到达，不得把已完成步骤回退为未完成。
    /// </summary>
    public void Merge(IReadOnlyList<HipotStepResult> parsed)
    {
        foreach (HipotStepResult step in parsed)
        {
            if (_stepsByNumber.TryGetValue(step.StepNumber, out HipotStepResult? existing)
                && existing.HasFinalVerdict
                && !step.HasFinalVerdict)
            {
                continue;
            }

            _stepsByNumber[step.StepNumber] = step;
        }
    }

    /// <summary>
    /// 测试是否已结束：所有已收集步骤均为终结论且 DC/IR 两步齐备。
    /// 未收集任何步骤、任一步骤仍为占位、或双步缺一 → false（继续等待）。
    /// </summary>
    public bool IsTestFinished
    {
        get
        {
            if (_stepsByNumber.Count == 0)
            {
                return false;
            }

            bool hasDc = false;
            bool hasIr = false;
            foreach (HipotStepResult step in _stepsByNumber.Values)
            {
                if (!step.HasFinalVerdict)
                {
                    return false;
                }

                hasDc |= HipotTestResponseParser.IsDcMode(step.Mode);
                hasIr |= HipotTestResponseParser.IsIrMode(step.Mode);
            }

            return hasDc && hasIr;
        }
    }

    /// <summary>已收步骤快照（按步骤号升序；测试收尾时交给上下文写结果集）</summary>
    public IReadOnlyList<HipotStepResult> Snapshot()
        => [.. _stepsByNumber.Values.OrderBy(step => step.StepNumber)];
}
