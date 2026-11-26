using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Module.VirtualPosition.Case
{
    /// <summary>
    /// 虚位的图表规格：逐字段转录自老程序 <c>InitChart()</c>（不得「看着差不多」）。
    /// <para>
    /// 参数来源（老工程 <c>三工位虚位工程\View\Form1.cs</c>）：
    /// 标题/轴标题/范围/网格/十次幂/字号/图例边框/画布尺寸与扭力一致；
    /// 曲线绘制顺序是 <c>Go → Go2 → Back → 拐点</c>（老程序先加 list1_1、再加 list1_1_back、最后 list1_2），
    /// 与「拼回总曲线」的顺序 <c>Go → Back → Go2</c> <b>不同</b> —— 两者各自声明，不要统一。
    /// </para>
    /// <para>
    /// 轴范围只为「无数据时兜底」：截图要求看到整条曲线，所以打开 <c>AutoScaleRange</c>。
    /// </para>
    /// </summary>
    public sealed class VirtualPositionCaseChartSpecProvider : ICaseChartSpecProvider
    {
        /// <summary>图表标题</summary>
        public const string Title = "角度-扭矩";

        /// <summary>X 轴标题</summary>
        public const string XTitle = "角度(deg)";

        /// <summary>Y 轴标题</summary>
        public const string YTitle = "扭矩(N.mm)";

        /// <summary>去程曲线标题</summary>
        public const string GoCurveTitle = "扭矩(去)";

        /// <summary>二次去程曲线标题</summary>
        public const string Go2CurveTitle = "扭矩(去2)";

        /// <summary>回程曲线标题</summary>
        public const string BackCurveTitle = "扭矩(回)";

        /// <summary>拐点曲线标题</summary>
        public const string InflectionCurveTitle = "拐点";

        /// <summary>单例（描述符纯委托，无状态）</summary>
        public static VirtualPositionCaseChartSpecProvider Instance { get; } = new();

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
                    new CaseChartCurve(GoCurveTitle, VirtualPositionCaseCurveAdapter.GoKey, "#FF0000"),
                    new CaseChartCurve(Go2CurveTitle, VirtualPositionCaseCurveAdapter.Go2Key, "#FF0000"),
                    new CaseChartCurve(BackCurveTitle, VirtualPositionCaseCurveAdapter.BackKey, "#0000FF"),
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
