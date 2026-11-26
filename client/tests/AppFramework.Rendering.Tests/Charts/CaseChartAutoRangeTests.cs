using AppFramework.Data.Processing.Models;
using AppFramework.Rendering.Charts;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Rendering.Tests.Charts;

/// <summary>
/// 图表轴范围自适应（<see cref="CaseChartAutoRange"/>）的护栏。
///
/// 为什么值得测：截图要求「一眼看到整条曲线」，而老程序的固定范围（-5~180 / -150~150）
/// 对行程/量程差别很大的档案会把曲线裁掉一半。这里钉住三件事：
/// 范围必须覆盖所有点（含留白）、数据不跨零时不把边界推过 0、空数据要回退到固定范围。
/// </summary>
public sealed class CaseChartAutoRangeTests
{
    [Fact]
    public void TryCompute_CoversEveryPointWithPadding()
    {
        // 数据远超出老程序固定范围（x 到 400、y 到 5000 再回到负值）
        IReadOnlyList<CaseChartCurveData> curves =
        [
            Curve("Go", [0, 100, 400], [0, 2500, 5000]),
            Curve("Back", [400, 0], [5000, -800]),
        ];

        Assert.True(CaseChartAutoRange.TryCompute(curves, out double xMin, out double xMax, out double yMin, out double yMax));

        Assert.True(xMin <= 0 && xMax >= 400, $"X 范围没盖住数据：{xMin}~{xMax}");
        Assert.True(yMin <= -800 && yMax >= 5000, $"Y 范围没盖住数据：{yMin}~{yMax}");
        // 留白存在但不过分（区间宽度的 5%）
        Assert.True(xMax < 400 * 1.2, $"X 留白过大：{xMax}");
        Assert.True(yMax < 5000 * 1.2, $"Y 留白过大：{yMax}");
    }

    [Fact]
    public void TryCompute_DoesNotCrossZeroWhenDataIsNonNegative()
    {
        // 扭矩/角度都是从 0 起的量：下界留白不应推到负半轴（否则曲线贴着底边）
        IReadOnlyList<CaseChartCurveData> curves = [Curve("Go", [0, 5, 12], [0, 120, 260])];

        Assert.True(CaseChartAutoRange.TryCompute(curves, out double xMin, out double xMax, out double yMin, out double yMax));

        Assert.Equal(0, xMin);
        Assert.Equal(0, yMin);
        Assert.True(xMax >= 12);
        Assert.True(yMax >= 260);
    }

    [Fact]
    public void TryCompute_SinglePoint_StillGivesUsableRange()
    {
        IReadOnlyList<CaseChartCurveData> curves = [Curve("Go", [3], [7])];

        Assert.True(CaseChartAutoRange.TryCompute(curves, out double xMin, out double xMax, out double yMin, out double yMax));

        Assert.True(xMax > xMin, "单一数据点也要有非零区间，否则 ZedGraph 除零");
        Assert.True(yMax > yMin);
    }

    [Fact]
    public void TryCompute_NoData_ReturnsFalseSoCallerFallsBackToFixedRange()
    {
        Assert.False(CaseChartAutoRange.TryCompute(null, out _, out _, out _, out _));
        Assert.False(CaseChartAutoRange.TryCompute([], out _, out _, out _, out _));
        Assert.False(CaseChartAutoRange.TryCompute([new CaseChartCurveData(CurveDecl(), null)], out _, out _, out _, out _));
        Assert.False(CaseChartAutoRange.TryCompute([Curve("Go", [double.NaN], [double.NaN])], out _, out _, out _, out _));
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static CaseChartCurveData Curve(string key, double[] xs, double[] ys)
        => new(CurveDecl(key), new CurveData(xs, ys));

    private static CaseChartCurve CurveDecl(string key = "Go") => new(key, key, "#FF0000");
}
