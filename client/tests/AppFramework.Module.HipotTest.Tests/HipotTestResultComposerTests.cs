using AppFramework.Data.Processing.Models;
using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest.Tests;

/// <summary>
/// 结果合成器 <see cref="HipotTestResultComposer.Compose"/> 的行为断言
/// （执行计划工作流 A，A6-4：纯函数、无硬件依赖）。
///
/// 为什么值得测：合成器把仪表步骤结果合成为「每步骤一项 + 总结果」，是判定与
/// 单位换算的唯一单点（A→mA、Ω→GΩ）。直流耐压的电压与泄漏电流、绝缘电阻的电压与
/// 绝缘电阻分别是同一测试项内的两个值（仪表一个结果 = 一个测试项——项数按仪表结果数定，
/// 不拆分也不多报）。一旦：
///  · 拆分/合并错 → 导出与上传的项数、列名错位（静默数据错误，不报错，最难发现）；
///  · 换算错 → 入库/上传数值错；判定松 → 漏放不良品；缺失/未完成步骤判过 → 误杀合格品。
/// 此处锁定：2 项的稳定名/NodeId/次序/标签（持久化与上传按此关联）、电压走 XValue/XLabel
/// 通道（导出列与预览文本自动携带）、换算结果值、双 PASS 才 OverallOk、
/// 缺失与占位（未完成）步骤的安全方向（NG + 错误文案 + 空值）。
/// </summary>
public sealed class HipotTestResultComposerTests
{
    private static HipotStepResult DcStep(bool pass, double voltsKv = 4.382, double amps = 0.000002)
        => new()
        {
            StepNumber = 1,
            Mode = "DC",
            VoltageKv = voltsKv,
            MeasuredValue = amps,
            Verdict = pass ? "PASS" : "FAIL",
            IsPass = pass,
        };

    private static HipotStepResult IrStep(bool pass, double voltsKv = 2.502, double ohms = 1.486e+11)
        => new()
        {
            StepNumber = 2,
            Mode = "IR",
            VoltageKv = voltsKv,
            MeasuredValue = ohms,
            Verdict = pass ? "PASS" : "FAIL",
            IsPass = pass,
        };

    [Fact]
    public void Compose_BothStepsPass_ProducesTwoItems_WithUnitConversionsAndLabels()
    {
        GraphExecutionResult result = HipotTestResultComposer.Compose([DcStep(true), IrStep(true)]);

        Assert.Equal(2, result.ItemResults.Count);
        Assert.True(result.OverallOk);
        Assert.False(result.IsEmptyCurve);

        // 直流耐压：主值=泄漏电流（A→mA）+ 电压（XValue 通道，导出列自动携带）
        TestItemResult dc = result.ItemResults[0];
        Assert.Equal(HipotTestResultComposer.DcItemName, dc.ItemName);
        Assert.True(dc.IsSuccess);
        Assert.Equal(0.002, dc.Value!.Value, 9);
        Assert.Equal(HipotTestResultComposer.DcValueLabel, dc.ValueLabel);
        Assert.Equal(4.382, dc.XValue!.Value, 6);
        Assert.Equal(HipotTestResultComposer.VoltageLabel, dc.XLabel);
        Assert.Null(dc.YValue);
        Assert.Equal(OutputAxis.X, dc.OutputAxis);
        Assert.True(dc.IsJudged);
        Assert.True(dc.IsOk);

        // 绝缘电阻：主值=绝缘电阻（Ω→GΩ）+ 电压
        TestItemResult ir = result.ItemResults[1];
        Assert.Equal(HipotTestResultComposer.IrItemName, ir.ItemName);
        Assert.True(ir.IsSuccess);
        Assert.Equal(148.6, ir.Value!.Value, 6);
        Assert.Equal(HipotTestResultComposer.IrValueLabel, ir.ValueLabel);
        Assert.Equal(2.502, ir.XValue!.Value, 6);
        Assert.Equal(HipotTestResultComposer.VoltageLabel, ir.XLabel);
        Assert.True(ir.IsJudged);
        Assert.True(ir.IsOk);

        Assert.All(result.ItemResults, item => Assert.True(item.ShouldPersist));
    }

    [Fact]
    public void Compose_DcFail_OverallNg_ButIrItemStillRecorded()
    {
        GraphExecutionResult result = HipotTestResultComposer.Compose([DcStep(false), IrStep(true)]);

        Assert.False(result.OverallOk);
        Assert.False(result.ItemResults[0].IsOk); // 直流耐压项 NG
        Assert.True(result.ItemResults[1].IsOk);  // IR 项独立判定，不因 DC 失败而丢弃
    }

    [Fact]
    public void Compose_MissingIrStep_MarksNg_SafeDirection()
    {
        // 只收到 DC 步（IR 步缺失，如仪器中断/超时兜底路径）：IR 项判 NG、空值、
        // 记录缺步错误；总结果必为 NG（安全方向：宁可误杀不可漏放）。
        GraphExecutionResult result = HipotTestResultComposer.Compose([DcStep(true)]);

        Assert.False(result.OverallOk);

        TestItemResult ir = result.ItemResults[1];
        Assert.False(ir.IsSuccess);
        Assert.NotNull(ir.Error);
        Assert.Null(ir.Value);
        Assert.Null(ir.XValue);
        Assert.False(ir.IsOk);
        Assert.True(ir.IsJudged);
    }

    [Fact]
    public void Compose_PlaceholderStep_TreatedAsIncomplete_SafeDirection()
    {
        // 超时兜底时点收到仍是占位（未完成）的步骤：结论 "-----" 不是终结论 →
        // 视为未完成（NG + 错误文案 + 空值），不得按任何缺省判 PASS
        HipotStepResult placeholder = new()
        {
            StepNumber = 2,
            Mode = "IR",
            Verdict = "-----",
        };

        GraphExecutionResult result = HipotTestResultComposer.Compose([DcStep(true), placeholder]);

        Assert.False(result.OverallOk);
        TestItemResult ir = result.ItemResults[1];
        Assert.False(ir.IsSuccess);
        Assert.NotNull(ir.Error);
        Assert.Null(ir.Value);
        Assert.False(ir.IsOk);
    }

    [Fact]
    public void Compose_EmptySteps_AllMissing_OverallNg()
    {
        // 设备未回帧的兜底路径：空集合成 2 项缺失（不抛异常），全部安全方向
        GraphExecutionResult result = HipotTestResultComposer.Compose([]);

        Assert.False(result.OverallOk);
        Assert.Equal(2, result.ItemResults.Count);
        Assert.All(result.ItemResults, item =>
        {
            Assert.False(item.IsSuccess);
            Assert.NotNull(item.Error);
            Assert.Null(item.Value);
            Assert.False(item.IsOk);
        });
    }

    [Fact]
    public void Compose_NullSteps_HandledAsEmpty()
    {
        GraphExecutionResult result = HipotTestResultComposer.Compose(null);

        Assert.False(result.OverallOk);
        Assert.Equal(2, result.ItemResults.Count);
    }

    [Fact]
    public void Compose_ItemContract_NamesNodeIdsAndOrder_AreStable()
    {
        // 2 项的稳定名/NodeId/次序是持久化列关联与上传通道映射的契约，被改即静默错位
        GraphExecutionResult result = HipotTestResultComposer.Compose([DcStep(true), IrStep(true)]);

        Assert.Equal(
            [HipotTestResultComposer.DcItemName, HipotTestResultComposer.IrItemName],
            result.ItemResults.Select(item => item.ItemName).ToArray());
        Assert.Equal(["HipotDc", "HipotIr"], result.ItemResults.Select(item => item.NodeId).ToArray());
        Assert.Equal([1, 2], result.ItemResults.Select(item => item.SortNumber).ToArray());
    }

    [Fact]
    public void Compose_DuplicateMode_KeepsLowestStepNumber()
    {
        // 同模式多步（仪表步骤 01/02 语义）：取步骤号最小者作为该模式结果源
        HipotStepResult late = new()
        {
            StepNumber = 9,
            Mode = "DC",
            VoltageKv = 9.9,
            MeasuredValue = 9.9,
            Verdict = "FAIL",
            IsPass = false,
        };

        GraphExecutionResult result = HipotTestResultComposer.Compose([late, DcStep(true), IrStep(true)]);

        Assert.Equal(4.382, result.ItemResults[0].XValue!.Value, 6);
        Assert.True(result.OverallOk);
    }

    [Fact]
    public void Compose_ScientificNotation_KeepsFullPrecision_NoExtraRounding()
    {
        // 仪表可给到小数点后 8 位以上的科学计数法：换算与合成不得额外舍入。
        // 断言与测试内同一 double 运算精确相等——任何 Math.Round/格式化截断都会破坏此等式。
        GraphExecutionResult result = HipotTestResultComposer.Compose(
            [DcStep(true, 4.38212345, 1.23456789e-07), IrStep(true, 2.502, 1.23456789012345e+11)]);

        Assert.Equal(1.23456789e-07 * 1000d, result.ItemResults[0].Value!.Value);
        Assert.Equal(1.23456789012345e+11 / 1e9, result.ItemResults[1].Value!.Value);
    }
}
