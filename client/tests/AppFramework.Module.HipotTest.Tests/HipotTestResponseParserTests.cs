using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest.Tests;

/// <summary>
/// TH9110 结果响应解析器 <see cref="HipotTestResponseParser"/> 的行为断言
/// （执行计划工作流 A，A6-4：纯函数、无硬件依赖）。
///
/// 为什么值得测：解析器是「仪表帧 → 持久化数据」的唯一入口，格式依据使用说明书
/// VER1.6 §5.2.7（<c>STEP n:模式,实际电压kV,实测值,结论;</c>，多步以分号分隔）。
/// 判错方向有二：
///  ① 漏解析 → 合成器按缺失步骤判 NG（安全但误杀合格品，损失产能）；
///  ② 错判定（把 FAIL 判成 PASS）→ 漏放不良品（不可接受）。
/// 故此处锁定：常规帧字段映射、容错（大小写/空白/中文分号/缺结论段默认不合格）、
/// 单段失败静默跳过、模式家族（DC/IR）判据、测试中状态帧的 "-----" 占位语义
/// （数值映射为 null、结论非终态——等待逻辑据此不早停）。
/// </summary>
public sealed class HipotTestResponseParserTests
{
    [Fact]
    public void Parse_TypicalTwoStepFrame_MapsAllFields()
    {
        // 说明书示例格式：DC 步实际电压 4.382 kV、实测 0.000002 A；IR 步实测 1.486e+11 Ω
        const string frame = "STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;";

        IReadOnlyList<HipotStepResult> results = HipotTestResponseParser.Parse(frame);

        Assert.Equal(2, results.Count);
        HipotStepResult dc = results[0];
        Assert.Equal(1, dc.StepNumber);
        Assert.Equal("DC", dc.Mode);
        Assert.Equal(4.382, dc.VoltageKv!.Value, 6);
        Assert.Equal(0.000002, dc.MeasuredValue!.Value, 12);
        Assert.Equal("PASS", dc.Verdict);
        Assert.True(dc.IsPass);

        HipotStepResult ir = results[1];
        Assert.Equal(2, ir.StepNumber);
        Assert.Equal("IR", ir.Mode);
        Assert.Equal(1.486e+11, ir.MeasuredValue!.Value, 4);
        Assert.Equal("PASS", ir.Verdict);
        Assert.True(ir.IsPass);
    }

    [Fact]
    public void Parse_IsCaseAndWhitespaceTolerant_AndSplitsByBothSemicolons()
    {
        // 大小写/空白/中文分号容错：两段分别以英文分号与中文分号分隔
        const string frame = "step 1 : dc , 4.4 , 0.000001 , pass ； Step2:IR,2.5,3.3e10,PASS";

        IReadOnlyList<HipotStepResult> results = HipotTestResponseParser.Parse(frame);

        Assert.Equal(2, results.Count);
        Assert.Equal(1, results[0].StepNumber);
        Assert.Equal("dc", results[0].Mode);
        Assert.True(results[0].IsPass);
        Assert.Equal(2, results[1].StepNumber);
        Assert.Equal("IR", results[1].Mode);
        Assert.True(results[1].IsPass);
    }

    [Fact]
    public void Parse_MissingVerdict_DefaultsToFail_SafeDirection()
    {
        // 结论段缺省（仅电压 + 实测两字段）：视为不合格（宁可误判 NG，不可漏放）
        const string frame = "STEP 1:DC,4.382,0.000002";

        IReadOnlyList<HipotStepResult> results = HipotTestResponseParser.Parse(frame);

        HipotStepResult step = Assert.Single(results);
        Assert.Equal(string.Empty, step.Verdict);
        Assert.False(step.IsPass);
        Assert.False(step.HasFinalVerdict); // 无结论段 = 未终态
    }

    [Fact]
    public void Parse_StatusFrame_Placeholders_MapToNullValuesAndNotFinal()
    {
        // 测试中状态帧（FETCh:AUTO=ON 时 FETCh? 返回当前测试状态）：未完成步骤字段为 "-----" 占位。
        // 数值映射为 null、结论非终态（HasFinalVerdict=false）——等待逻辑据此继续等待；
        // 旧实现要求数值必须可解析，会把整段丢弃 → 永远凑不齐两步只能等超时。
        const string frame = "STEP 1:DC,-----,-----,-----;STEP 2:IR,-----,-----,-----;";

        IReadOnlyList<HipotStepResult> results = HipotTestResponseParser.Parse(frame);

        Assert.Equal(2, results.Count);
        Assert.Null(results[0].VoltageKv);
        Assert.Null(results[0].MeasuredValue);
        Assert.Equal("-----", results[0].Verdict);
        Assert.False(results[0].HasFinalVerdict);
        Assert.False(results[0].IsPass);
        Assert.Null(results[1].MeasuredValue);
        Assert.False(results[1].HasFinalVerdict);
    }

    [Fact]
    public void Parse_ScientificNotation_KeepsFullPrecision()
    {
        // 仪表返回科学计数法、小数位可达 8 位以上：解析必须无损（double 精确往返，不吞精度）
        const string frame = "STEP 1:DC,4.38212345,1.23456789e-07,PASS;STEP 2:IR,2.502,1.23456789012345e+11,PASS;";

        IReadOnlyList<HipotStepResult> results = HipotTestResponseParser.Parse(frame);

        Assert.Equal(2, results.Count);
        Assert.Equal(4.38212345, results[0].VoltageKv!.Value);
        Assert.Equal(1.23456789e-07, results[0].MeasuredValue!.Value);
        Assert.Equal(1.23456789012345e+11, results[1].MeasuredValue!.Value);
    }

    [Theory]
    [InlineData("PASS", true)]
    [InlineData("FAIL", true)]
    [InlineData("大于上限", true)]
    [InlineData("-----", false)]
    [InlineData("----", false)]
    [InlineData("-", false)]
    [InlineData("", false)]
    public void HasFinalVerdict_OnlyDashPlaceholders_AreNotFinal(string verdict, bool expected)
    {
        // 终结论判定：非空且非全 '-'（含空白容错）才算仪器给出的最终结论
        HipotStepResult step = new() { Verdict = verdict };

        Assert.Equal(expected, step.HasFinalVerdict);
    }

    [Theory]
    [InlineData("FAIL")]
    [InlineData("大于上限")]
    [InlineData("小于下限")]
    [InlineData("ARC FAIL")]
    [InlineData("GFI FAIL")]
    public void Parse_NonPassVerdicts_AreRejected(string verdict)
    {
        // 判定收窄为「明确 PASS 才通过」：ARC/GFI 等异常文本一律收窄为 NG（安全方向）
        IReadOnlyList<HipotStepResult> results =
            HipotTestResponseParser.Parse($"STEP 1:DC,4.382,0.000002,{verdict}");

        Assert.False(Assert.Single(results).IsPass);
    }

    [Fact]
    public void Parse_InvalidSegments_AreSkippedSilently()
    {
        // 乱码段/数值非法/无步骤号段：静默跳过，不影响后续有效段
        const string frame = "garbage;STEP 1:DC,notanumber,0.1,PASS;STEP:DC,4.3,0.1,PASS;STEP 2:IR,2.5,3e10,PASS";

        IReadOnlyList<HipotStepResult> results = HipotTestResponseParser.Parse(frame);

        HipotStepResult step = Assert.Single(results);
        Assert.Equal(2, step.StepNumber);
        Assert.Equal("IR", step.Mode);
        Assert.True(step.IsPass);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_EmptyOrNull_ReturnsEmptyList(string? frame)
    {
        Assert.Empty(HipotTestResponseParser.Parse(frame));
    }

    [Theory]
    [InlineData("DC", true)]
    [InlineData("DCW", true)]
    [InlineData("dc", true)]
    [InlineData("IR", false)]
    [InlineData("Ir", false)]
    public void IsDcMode_DetectsDcFamily(string mode, bool expected)
    {
        Assert.Equal(expected, HipotTestResponseParser.IsDcMode(mode));
    }

    [Theory]
    [InlineData("IR", true)]
    [InlineData("ir", true)]
    [InlineData("DC", false)]
    [InlineData("DCW", false)]
    public void IsIrMode_DetectsIrFamily(string mode, bool expected)
    {
        Assert.Equal(expected, HipotTestResponseParser.IsIrMode(mode));
    }
}
