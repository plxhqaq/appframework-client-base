using System.Windows;
using System.Windows.Media;
// 别名：本工程全局引入 System.Drawing，Point 与 System.Drawing.Point 同名会报 CS0104
using Point = System.Windows.Point;

namespace AppFramework.View.Archive.Controls
{
    /// <summary>
    /// 画布几何与缩放口径（编辑页与预览页共用一份，避免两处各自硬编码产生半像素级错位）。
    /// </summary>
    internal static class GraphCanvasMetrics
    {
        /// <summary>节点卡宽度（与卡片模板一致；连线端点、端口、适应视图包围盒共用）</summary>
        public const double NodeWidth = 216d;

        /// <summary>节点卡高度（卡片高度刻意固定，避免与连线几何错位）</summary>
        public const double NodeHeight = 72d;

        /// <summary>缩放范围下限（与编辑器 VM 同口径）</summary>
        public const double MinZoom = 0.25d;

        /// <summary>缩放范围上限</summary>
        public const double MaxZoom = 2.0d;

        /// <summary>贝塞尔控制点水平外伸下限（近距连线也能保持弧形）</summary>
        private const double MinControlOffset = 40d;

        /// <summary>
        /// 连线几何：起点=源节点右端口中点，终点=目标节点左端口中点，
        /// 控制点水平外伸（间距一半、下限 40）。返回的几何已冻结，可跨线程安全共享。
        /// </summary>
        public static PathGeometry BuildConnectionGeometry(Point start, Point end)
        {
            double offset = Math.Max(Math.Abs(end.X - start.X) / 2, MinControlOffset);

            PathFigure figure = new()
            {
                StartPoint = start,
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new BezierSegment(
                new Point(start.X + offset, start.Y),
                new Point(end.X - offset, end.Y),
                end,
                true));

            PathGeometry geometry = new();
            geometry.Figures.Add(figure);
            geometry.Freeze();
            return geometry;
        }

        /// <summary>源节点右端口坐标（连线起点）</summary>
        public static Point GetOutputPortPoint(double editorX, double editorY)
            => new(editorX + NodeWidth, editorY + NodeHeight / 2);

        /// <summary>目标节点左端口坐标（连线终点）</summary>
        public static Point GetInputPortPoint(double editorX, double editorY)
            => new(editorX, editorY + NodeHeight / 2);
    }
}
