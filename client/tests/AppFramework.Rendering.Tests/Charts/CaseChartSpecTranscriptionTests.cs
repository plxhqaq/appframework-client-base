using AppFramework.Module.TorqueTest.Case;
using AppFramework.Module.VirtualPosition.Case;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Rendering.Charts;

namespace AppFramework.Rendering.Tests.Charts;

/// <summary>
/// 模块 ChartSpec 的「逐字段转录」护栏（防转录错位的主要测试）。
///
/// 为什么值得逐字段断言：老结构的图要求与老程序 <c>InitChart()</c> 一模一样，
/// 而这些参数是人工从老工程源码抄过来的 —— 手抄最容易出的错就是「范围写成 0~20」
/// 「画布用了别的工程尺寸」，肉眼看图看不出来，只有把常量钉在测试里才守得住。
/// 改模块里的任何一个常量都必须同步改这里（这是刻意的耦合）。
///
/// 另外钉住一个<b>刻意偏离老程序</b>的地方：轴范围开着 <c>AutoScaleRange</c>。
/// 老程序把 X 固定在 -5~180、Y 固定在 -150~150，超出默认区间的曲线会被裁掉；
/// 批量导出的截图要求「一眼看到整条曲线」，所以这里的范围只是无数据时的兜底。
/// </summary>
public sealed class CaseChartSpecTranscriptionTests
{
    [Fact]
    public void TorqueSpec_MatchesLegacyInitChart()
    {
        CaseChartSpec spec = TorqueCaseChartSpecProvider.Instance.GetChartSpec(Context(CaseStorageLayout.Legacy));

        // 标题与轴标题（老程序 InitChart 原文）
        Assert.Equal("角度-扭矩", spec.Title);
        Assert.Equal("角度(deg)", spec.XTitle);
        Assert.Equal("扭矩(N.mm)", spec.YTitle);

        // 轴范围与刻度（老程序 XAxis.Scale.Min/Max、YAxis.Scale.Min/Max；未设次刻度 → 后端默认）
        Assert.Equal(-5, spec.XMin);
        Assert.Equal(180, spec.XMax);
        Assert.Equal(-150, spec.YMin);
        Assert.Equal(150, spec.YMax);
        Assert.Null(spec.XMinorStep);
        Assert.True(spec.AutoScaleRange, "截图要自适应整条曲线：不能沿用固定范围把曲线裁掉");

        // 网格 / 十次幂 / 字号 / 字体 / 画布（= zedGraphControl1.Size）
        Assert.True(spec.ShowXMajorGrid);
        Assert.True(spec.ShowYMajorGrid);
        Assert.False(spec.UseTenPowerOnY);
        Assert.Equal(15, spec.TitleFontSize);
        Assert.Equal(12, spec.LegendFontSize);
        Assert.Equal("Arial", spec.FontFamily);
        Assert.Equal(624, spec.CanvasWidth);
        Assert.Equal(389, spec.CanvasHeight);

        // 曲线顺序 = 老程序 AddCurve 顺序 = 图例顺序
        Assert.NotNull(spec.Curves);
        Assert.Equal(3, spec.Curves!.Count);

        AssertCurve(spec.Curves[0], "扭矩(去)", TorqueCaseCurveAdapter.GoKey, "#FF0000", showLine: true);
        AssertCurve(spec.Curves[1], "扭矩(回)", TorqueCaseCurveAdapter.BackKey, "#0000FF", showLine: true);
        AssertInflectionCurve(spec.Curves[2]);
    }

    [Fact]
    public void VirtualPositionSpec_MatchesLegacyInitChart()
    {
        CaseChartSpec spec = VirtualPositionCaseChartSpecProvider.Instance.GetChartSpec(Context(CaseStorageLayout.Legacy));

        Assert.Equal("角度-扭矩", spec.Title);
        Assert.Equal("角度(deg)", spec.XTitle);
        Assert.Equal("扭矩(N.mm)", spec.YTitle);
        Assert.Equal(-5, spec.XMin);
        Assert.Equal(180, spec.XMax);
        Assert.Equal(-150, spec.YMin);
        Assert.Equal(150, spec.YMax);
        Assert.Null(spec.XMinorStep);
        Assert.True(spec.AutoScaleRange);
        Assert.True(spec.ShowXMajorGrid);
        Assert.True(spec.ShowYMajorGrid);
        Assert.False(spec.UseTenPowerOnY);
        Assert.Equal(15, spec.TitleFontSize);
        Assert.Equal(12, spec.LegendFontSize);
        Assert.Equal("Arial", spec.FontFamily);
        Assert.Equal(624, spec.CanvasWidth);
        Assert.Equal(389, spec.CanvasHeight);

        // 绘制顺序 Go → Go2 → Back → 拐点（≠ 拼回顺序 Go → Back → Go2）
        Assert.NotNull(spec.Curves);
        Assert.Equal(4, spec.Curves!.Count);
        AssertCurve(spec.Curves[0], "扭矩(去)", VirtualPositionCaseCurveAdapter.GoKey, "#FF0000", showLine: true);
        AssertCurve(spec.Curves[1], "扭矩(去2)", VirtualPositionCaseCurveAdapter.Go2Key, "#FF0000", showLine: true);
        AssertCurve(spec.Curves[2], "扭矩(回)", VirtualPositionCaseCurveAdapter.BackKey, "#0000FF", showLine: true);
        AssertInflectionCurve(spec.Curves[3]);
    }

    [Fact]
    public void BothModules_DeclareSameChartFrame()
    {
        // 两个模块的「图表外壳」必须一致（同款工位界面）；差异只允许出现在曲线集合
        CaseChartSpec torque = TorqueCaseChartSpecProvider.Instance.GetChartSpec(Context(CaseStorageLayout.Legacy));
        CaseChartSpec virtualPosition = VirtualPositionCaseChartSpecProvider.Instance.GetChartSpec(Context(CaseStorageLayout.Legacy));

        Assert.Equal(torque.Title, virtualPosition.Title);
        Assert.Equal(torque.XTitle, virtualPosition.XTitle);
        Assert.Equal(torque.YTitle, virtualPosition.YTitle);
        Assert.Equal(torque.XMin, virtualPosition.XMin);
        Assert.Equal(torque.XMax, virtualPosition.XMax);
        Assert.Equal(torque.YMin, virtualPosition.YMin);
        Assert.Equal(torque.YMax, virtualPosition.YMax);
        Assert.Equal(torque.XMinorStep, virtualPosition.XMinorStep);
        Assert.Equal(torque.AutoScaleRange, virtualPosition.AutoScaleRange);
        Assert.Equal(torque.CanvasWidth, virtualPosition.CanvasWidth);
        Assert.Equal(torque.CanvasHeight, virtualPosition.CanvasHeight);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static CaseChartRenderContext Context(CaseStorageLayout layout) => new(
        "SN-TEST", 1, "档案A", new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local), layout);

    private static void AssertCurve(
        CaseChartCurve curve, string title, string sourceKey, string colorHex, bool showLine)
    {
        Assert.Equal(title, curve.Title);
        Assert.Equal(sourceKey, curve.SourceKey);
        Assert.Equal(colorHex, curve.ColorHex);
        Assert.Equal(showLine, curve.ShowLine);
        Assert.Null(curve.Symbol);
    }

    /// <summary>
    /// 拐点曲线：标注点系列（运行时注入的点类测试项）+ 不画线、黑色实心圆、尺寸 5
    /// （老程序 SymbolType.Circle + Fill + Size=5）
    /// </summary>
    private static void AssertInflectionCurve(CaseChartCurve curve)
    {
        Assert.Equal("拐点", curve.Title);
        Assert.Equal(CaseChartCurve.MarkerSeriesKey, curve.SourceKey);
        Assert.Equal("#000000", curve.ColorHex);
        Assert.False(curve.ShowLine);
        Assert.NotNull(curve.Symbol);
        Assert.Equal("Circle", curve.Symbol!.Shape);
        Assert.Equal("#000000", curve.Symbol.FillColorHex);
        Assert.Equal(5, curve.Symbol.Size);
    }
}
