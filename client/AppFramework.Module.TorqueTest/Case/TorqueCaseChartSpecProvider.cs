using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Module.TorqueTest.Case
{
    /// <summary>
    /// 扭力的图表规格：逐字段转录自老程序 <c>InitChart()</c>（不得「看着差不多」）。
    /// <para>
    /// 参数来源（老工程 <c>三工位扭力工程_增加下降沿计算选项_20260805\View\Form1.cs</c>）：
    /// 标题/轴标题/范围/网格/十次幂/字号/图例边框/画布尺寸/三条曲线（去程红、回程蓝、拐点黑圈）。
    /// 改这里的任何一个常量都必须同步改 <c>CaseChartSpecTranscriptionTests</c>。
    /// </para>
    /// <para>
    /// 轴范围只为「无数据时兜底」：截图要求看到整条曲线，所以打开 <c>AutoScaleRange</c>，
    /// 让渲染器按真实数据取范围 —— 不同档案的行程/量程差异很大，固定 -5~180 / -150~150 会把曲线裁掉。
    /// </para>
    /// </summary>
    public sealed class TorqueCaseChartSpecProvider : ICaseChartSpecProvider
    {
        /// <summary>图表标题</summary>
        public const string Title = "角度-扭矩";

        /// <summary>X 轴标题</summary>
        public const string XTitle = "角度(deg)";

        /// <summary>Y 轴标题</summary>
        public const string YTitle = "扭矩(N.mm)";

        /// <summary>去程曲线标题</summary>
        public const string GoCurveTitle = "扭矩(去)";

        /// <summary>回程曲线标题</summary>
        public const string BackCurveTitle = "扭矩(回)";

        /// <summary>拐点曲线标题</summary>
        public const string InflectionCurveTitle = "拐点";

        /// <summary>单例（描述符纯委托，无状态）</summary>
        public static TorqueCaseChartSpecProvider Instance { get; } = new();

        /// <inheritdoc />
        public CaseChartSpec GetChartSpec(CaseChartRenderContext context)
        {
            return new CaseChartSpec(
                Title: Title,
                XTitle: XTitle,
                YTitle: YTitle,
                // 老程序 InitChart() 的固定默认范围（仅作无数据兜底）
                XMin: -5,
                XMax: 180,
                YMin: -150,
                YMax: 150,
                ShowXMajorGrid: true,
                ShowYMajorGrid: true,
                UseTenPowerOnY: false,
                TitleFontSize: 15,
                LegendFontSize: 12,
                FontFamily: "Arial",
                // 老程序 zedGraphControl1.Size
                CanvasWidth: 624,
                CanvasHeight: 389,
                Curves:
                [
                    new CaseChartCurve(GoCurveTitle, TorqueCaseCurveAdapter.GoKey, "#FF0000"),
                    new CaseChartCurve(BackCurveTitle, TorqueCaseCurveAdapter.BackKey, "#0000FF"),
                    new CaseChartCurve(
                        InflectionCurveTitle,
                        CaseChartCurve.MarkerSeriesKey,
                        "#000000",
                        ShowLine: false,
                        LineWidth: 1d,
                        Symbol: new CaseChartSymbol("Circle", "#000000", 5)),
                ],
                AutoScaleRange: true);
        }
    }
}
