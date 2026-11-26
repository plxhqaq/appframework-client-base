using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Rendering.Tests.Charts;

/// <summary>
/// 图表标注点抽取（<see cref="CaseChartMarkerCollector"/>）的口径护栏。
///
/// 为什么值得测：老结构导出必须「与老程序效果一致」——老程序的「界面显示」复选框
/// 只控制输出列表里该项是否显示，<b>曲线上的拐点/峰谷照样标</b>。一旦这里顺手把
/// IsHidden 项筛掉，导出的老结构图就会缺标点，与现场老程序截图对不上。
/// 同时钉住「只标拐点/局部峰谷」「值类项不产生标点」「非有限坐标跳过（否则渲染后端抛异常）」。
/// </summary>
public sealed class CaseChartMarkerCollectorTests
{
    [Fact]
    public void Collect_KeepsHiddenPointItems()
    {
        // 核心口径：隐藏项（输出列表里取消勾选）仍然要打标点
        IReadOnlyList<CaseChartMarker> markers = CaseChartMarkerCollector.Collect(
        [
            new TestItemResult
            {
                ItemName = "Z0",
                IsHidden = true,
                Marker = new CurvePoint(-94.7, -155.621),
                MarkerSourceToolId = "Curve.InflectionPoint",
                OutputAxis = OutputAxis.X,
            },
        ]);

        CaseChartMarker marker = Assert.Single(markers);
        Assert.Equal("Z0", marker.Label);
        Assert.Equal(-94.7, marker.X);
        Assert.Equal(-155.621, marker.Y);
    }

    [Fact]
    public void Collect_SkipsValueItemsWithoutMarker()
    {
        // 纯值项（统计/表达式计算）没有标注点，不能凭空造一个
        IReadOnlyList<CaseChartMarker> markers = CaseChartMarkerCollector.Collect(
        [
            new TestItemResult { ItemName = "H1.2-H1.1", Value = 8.35 },
            new TestItemResult
            {
                ItemName = "Z0",
                Marker = new CurvePoint(1, 2),
                MarkerSourceToolId = "Curve.InflectionPoint",
            },
        ]);

        CaseChartMarker marker = Assert.Single(markers);
        Assert.Equal("Z0", marker.Label);
    }

    [Fact]
    public void Collect_SkipsNonFiniteCoordinates()
    {
        // NaN/∞ 落到渲染后端会让 ZedGraph/ScottPlot 抛异常，整张图都出不来
        IReadOnlyList<CaseChartMarker> markers = CaseChartMarkerCollector.Collect(
        [
            new TestItemResult
            {
                ItemName = "NaN",
                Marker = new CurvePoint(double.NaN, 1),
                MarkerSourceToolId = "Curve.InflectionPoint",
            },
            new TestItemResult
            {
                ItemName = "Inf",
                Marker = new CurvePoint(1, double.PositiveInfinity),
                MarkerSourceToolId = "Curve.LocalExtrema",
            },
        ]);

        Assert.Empty(markers);
    }

    [Fact]
    public void Collect_CarriesConfiguredColors()
    {
        // 颜色必须透传到渲染层，否则模块配置的标点色在老结构图里丢失
        IReadOnlyList<CaseChartMarker> markers = CaseChartMarkerCollector.Collect(
        [
            new TestItemResult
            {
                ItemName = "Z0",
                Marker = new CurvePoint(1, 2),
                MarkerSourceToolId = "Curve.InflectionPoint",
                MarkerColor = "#FF0000",
                MarkerLabelColor = "#00FF00",
            },
        ]);

        CaseChartMarker marker = Assert.Single(markers);
        Assert.Equal("#FF0000", marker.ColorHex);
        Assert.Equal("#00FF00", marker.LabelColorHex);
    }

    [Theory]
    [InlineData("Curve.InflectionPoint")]
    [InlineData("Curve.LocalExtrema")]
    public void Collect_KeepsInflectionAndLocalExtrema(string toolId)
    {
        // 老程序只给拐点 / 局部峰谷打点，这两类必须保留
        IReadOnlyList<CaseChartMarker> markers = CaseChartMarkerCollector.Collect(
        [
            new TestItemResult { ItemName = "P", Marker = new CurvePoint(3, 4), MarkerSourceToolId = toolId },
        ]);

        Assert.Single(markers);
    }

    [Theory]
    [InlineData("Curve.Interpolate")]
    [InlineData("Curve.SectionStatistics")]
    [InlineData("Curve.SectionStatisticsEnhanced")]
    [InlineData("Curve.CoordinateEnhanced")]
    [InlineData("Correct.Point")]
    public void Collect_SkipsOtherAlgorithmTypes(string toolId)
    {
        // 其余测试类型（插值/分段统计/坐标/校正）老程序曲线上一律不标注
        IReadOnlyList<CaseChartMarker> markers = CaseChartMarkerCollector.Collect(
        [
            new TestItemResult { ItemName = "P", Marker = new CurvePoint(3, 4), MarkerSourceToolId = toolId },
        ]);

        Assert.Empty(markers);
    }

    [Fact]
    public void Collect_SkipsWhenSourceToolIdMissing()
    {
        // 溯源不到上游算法节点（例：内置输出项直接接数据源）→ 不标点，不能默认当成拐点
        IReadOnlyList<CaseChartMarker> markers = CaseChartMarkerCollector.Collect(
        [
            new TestItemResult { ItemName = "P", Marker = new CurvePoint(3, 4) },
        ]);

        Assert.Empty(markers);
    }

    [Fact]
    public void Collect_NullOrEmpty_ReturnsEmpty()
    {
        Assert.Empty(CaseChartMarkerCollector.Collect(null));
        Assert.Empty(CaseChartMarkerCollector.Collect([]));
    }
}
