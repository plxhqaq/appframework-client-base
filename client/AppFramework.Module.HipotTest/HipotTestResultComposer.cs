// ============================================================================
//  文件：HipotTestResultComposer.cs
//  说明：绝缘耐压测试结果合成器（纯函数，无状态）。
//        把仪表步骤结果合成数据链统一的 GraphExecutionResult：一个仪表步骤结果
//        = 一个持久化测试项（仪表给多少结果就记多少项——直流耐压的电压与电流、
//        绝缘电阻的电压与电阻分别同属一个测试项，不拆分也不多报）。
//        测试项（中文稳定常量名，供持久化/上传/报表列关联）：
//        - 直流耐压（主值=泄漏电流 mA；电压经 XValue 通道携带）
//        - 绝缘电阻（主值=绝缘电阻 GΩ；电压经 XValue 通道携带）
//        电压走 XValue/XLabel：详细 CSV 的 X 列与合成 XLSX 的角度列自动携带（写入器零改动）；
//        历史预览按 XLabel 显示为「电压(kV)=4.382」。数值保持 double 全精度（不吞小数位）。
//        单位换算单点在此完成：协议基单位（A / Ω）→ 界面/持久化单位（mA / GΩ）。
//        缺失或未终（占位 "-----"）步骤：对应项 IsSuccess=false + Error 提示 +
//        IsOk=false（安全方向），总结果必为 NG；缺步项不含数值（空值）。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest;

/// <summary>
/// 绝缘耐压测试结果合成器：仪表步骤结果 → 数据链执行结果（每步骤一项 + 总结果）。
/// </summary>
public static class HipotTestResultComposer
{
    /// <summary>测试项名：直流耐压（主值=泄漏电流，X=实测电压；判定=直流耐压步结论）</summary>
    public const string DcItemName = "直流耐压";

    /// <summary>测试项名：绝缘电阻（主值=绝缘电阻，X=实测电压；判定=绝缘电阻步结论）</summary>
    public const string IrItemName = "绝缘电阻";

    /// <summary>电压字段标签（两测试项共有；预览文本/导出时与主值区分显示）</summary>
    public const string VoltageLabel = "电压(kV)";

    /// <summary>直流耐压主值字段标签（协议 A → 展示单位 mA）</summary>
    public const string DcValueLabel = "泄漏电流(mA)";

    /// <summary>绝缘电阻主值字段标签（协议 Ω → 展示单位 GΩ）</summary>
    public const string IrValueLabel = "绝缘电阻(GΩ)";

    /// <summary>每安培对应的毫安数（协议基单位 A → 展示单位 mA）</summary>
    private const double MilliampsPerAmp = 1000d;

    /// <summary>每吉欧对应的欧姆数（协议基单位 Ω → 展示单位 GΩ）</summary>
    private const double OhmsPerGigaOhm = 1e9;

    /// <summary>协议基单位 A → 展示/持久化单位 mA（合成与主页测试中实时显示共用，保持所见即所存）</summary>
    public static double ToMilliamps(double amps) => amps * MilliampsPerAmp;

    /// <summary>协议基单位 Ω → 展示/持久化单位 GΩ（合成与主页测试中实时显示共用）</summary>
    public static double ToGigaOhms(double ohms) => ohms / OhmsPerGigaOhm;

    /// <summary>
    /// 合成测试结果。判定规则：总结果 = 直流耐压步与绝缘电阻步「双终结论且双 PASS」之与；
    /// 任一步骤缺失或仍未终（占位 "-----"）→ 对应项 NG、总结果 NG。
    /// 无曲线/无持久化请求/无分级（全部 null）。
    /// </summary>
    /// <param name="stepResults">仪表返回的步骤结果集（可为空集——设备未回帧时的兜底路径）</param>
    public static GraphExecutionResult Compose(IReadOnlyList<HipotStepResult>? stepResults)
    {
        IReadOnlyList<HipotStepResult> steps = stepResults ?? [];
        HipotStepResult? dc = FindStep(steps, HipotTestResponseParser.IsDcMode);
        HipotStepResult? ir = FindStep(steps, HipotTestResponseParser.IsIrMode);
        string incompleteText = LanguageManager.Instance["HIP_Err_MissingStep"];

        List<TestItemResult> items =
        [
            BuildItem(
                name: DcItemName,
                nodeId: "HipotDc",
                sortNumber: 1,
                valueLabel: DcValueLabel,
                step: dc,
                // 协议基单位 A → 展示/持久化单位 mA（0.000002 A → 0.002 mA）
                value: dc?.MeasuredValue * MilliampsPerAmp,
                incompleteText: incompleteText),
            BuildItem(
                name: IrItemName,
                nodeId: "HipotIr",
                sortNumber: 2,
                valueLabel: IrValueLabel,
                step: ir,
                // 协议基单位 Ω → 展示/持久化单位 GΩ（1.486e+11 Ω → 148.6 GΩ）
                value: ir?.MeasuredValue / OhmsPerGigaOhm,
                incompleteText: incompleteText),
        ];

        return new GraphExecutionResult
        {
            ItemResults = items,
            IsEmptyCurve = false,
            OverallOk = items.All(item => item.IsSuccess && item.IsOk),
        };
    }

    /// <summary>
    /// 合成单个测试项：主值 + 电压（XValue/XLabel 通道）+ 判定字段。
    /// 步骤缺失或未终（占位 "-----"）→ IsSuccess=false、Error 提示、判定项 NG（安全方向）。
    /// </summary>
    private static TestItemResult BuildItem(
        string name,
        string nodeId,
        int sortNumber,
        string valueLabel,
        HipotStepResult? step,
        double? value,
        string incompleteText)
    {
        bool hasFinal = step?.HasFinalVerdict == true;
        return new TestItemResult
        {
            ItemName = name,
            NodeId = nodeId,
            SortNumber = sortNumber,
            IsSuccess = hasFinal,
            Error = hasFinal ? null : incompleteText,
            Value = value,
            ValueLabel = valueLabel,
            XValue = step?.VoltageKv,
            XLabel = VoltageLabel,
            OutputAxis = OutputAxis.X,
            IsJudged = true,
            IsOk = step?.IsPass ?? false,
            ShouldPersist = true,
        };
    }

    /// <summary>按模式谓词取步骤结果（同模式多步时取步骤号最小者，对应步骤 01/02 语义）</summary>
    private static HipotStepResult? FindStep(
        IReadOnlyList<HipotStepResult> steps,
        Func<string, bool> modePredicate)
    {
        HipotStepResult? found = null;
        foreach (HipotStepResult step in steps)
        {
            if (!modePredicate(step.Mode))
            {
                continue;
            }

            if (found is null || step.StepNumber < found.StepNumber)
            {
                found = step;
            }
        }

        return found;
    }
}
