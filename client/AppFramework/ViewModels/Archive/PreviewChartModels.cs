namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 测试预览图表的曲线描述（VM → 视图的单向指令集；ScottPlot 控件为命令式 API，无数据绑定入口）。
    /// </summary>
    internal sealed record PreviewCurveLine(string Key, double[] X, double[] Y, string? Color, string? Label, bool Dashed);

    /// <summary>测试预览图表的标点描述（测试项判定点）。</summary>
    internal sealed record PreviewMarkerPoint(
        string Key, double X, double Y, string Label, string Color, string? LabelColor, bool ShowLabel, bool Visible);

    /// <summary>X 轴方向区间带（判定/选择范围的底色）。</summary>
    internal sealed record PreviewXSpan(string Key, double X1, double X2, string? Color);

    /// <summary>Y 轴方向区间带。</summary>
    internal sealed record PreviewYSpan(string Key, double Y1, double Y2, string? Color);

    /// <summary>单条叠加线（横向虚线/竖线；用于范围端点与阈值）。</summary>
    internal sealed record PreviewLineMark(string Key, double Value, bool Horizontal, string? Color, string? Label, bool Dashed);

    /// <summary>
    /// 一次重绘所需的全部图表元素。
    /// <see cref="FocusXMin"/>/<see cref="FocusXMax"/> 非空时视图按该区间聚焦 X（Y 自适应）。
    /// </summary>
    internal sealed class PreviewChartData
    {
        /// <summary>曲线（导入曲线 / 曲线输出结果 / 聚焦节点输出）</summary>
        public List<PreviewCurveLine> Curves { get; } = [];

        /// <summary>标点（测试项判定点）</summary>
        public List<PreviewMarkerPoint> Markers { get; } = [];

        /// <summary>X 方向区间带</summary>
        public List<PreviewXSpan> XSpans { get; } = [];

        /// <summary>Y 方向区间带</summary>
        public List<PreviewYSpan> YSpans { get; } = [];

        /// <summary>叠加线</summary>
        public List<PreviewLineMark> Lines { get; } = [];

        /// <summary>聚焦用 X 下界（null=不适配）</summary>
        public double? FocusXMin { get; set; }

        /// <summary>聚焦用 X 上界（null=不适配）</summary>
        public double? FocusXMax { get; set; }
    }
}
