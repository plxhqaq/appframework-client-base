using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 曲线输出节点的包络可视化数据（标样 + 上下限点集）。
    /// 从节点参数现算、仅内存使用：节点编辑页的包络预览控件撤除后，图表侧仍需在「点集尚未参与执行」
    /// 或执行结果未携带包络时补画上下限，故把原 <c>GraphNodeViewModel.RebuildEnvelopePreview</c> 的读参口径迁到这里。
    /// </summary>
    internal sealed class PreviewEnvelopeData
    {
        /// <summary>标样曲线 X（无有效标样文件为 null）</summary>
        public double[]? StdX { get; init; }

        /// <summary>标样曲线 Y</summary>
        public double[]? StdY { get; init; }

        /// <summary>上限点集 X</summary>
        public double[]? UpperX { get; init; }

        /// <summary>上限点集 Y</summary>
        public double[]? UpperY { get; init; }

        /// <summary>下限点集 X</summary>
        public double[]? LowerX { get; init; }

        /// <summary>下限点集 Y</summary>
        public double[]? LowerY { get; init; }

        /// <summary>包络线颜色（规范化后的 #RRGGBB）</summary>
        public string Color { get; init; } = CurveMath.DefaultCurveColor;

        /// <summary>是否存在可绘制数据</summary>
        public bool HasAny =>
            StdX is { Length: > 0 } || UpperX is { Length: > 0 } || LowerX is { Length: > 0 };
    }

    /// <summary>按曲线输出节点参数构建包络可视化数据（不写回参数、不做判定）。</summary>
    internal static class PreviewEnvelopeBuilder
    {
        /// <summary>曲线输出工具标识（仅该工具带包络参数）</summary>
        private const string CurveDisplayToolId = "Output.CurveDisplay";

        /// <summary>
        /// 构建包络数据；非曲线输出节点或无任何可绘制数据时返回 null。
        /// </summary>
        public static PreviewEnvelopeData? Build(GraphNode? node)
        {
            if (node is null || !string.Equals(node.ToolId, CurveDisplayToolId, StringComparison.Ordinal))
            {
                return null;
            }

            double[]? stdX = null;
            double[]? stdY = null;
            if (CurveFileIO.TryReadCurve(ReadText(node, "standardCurveFile"), out CurveData? standard, out _)
                && standard is not null)
            {
                stdX = standard.X;
                stdY = standard.Y;
            }

            (double[]? X, double[]? Y) upper = ReadPoints(node, "upperPoints");
            (double[]? X, double[]? Y) lower = ReadPoints(node, "lowerPoints");

            PreviewEnvelopeData data = new()
            {
                StdX = stdX,
                StdY = stdY,
                UpperX = upper.X,
                UpperY = upper.Y,
                LowerX = lower.X,
                LowerY = lower.Y,
                Color = CurveMath.NormalizeCurveColor(ReadText(node, "envelopeColor"))
            };

            return data.HasAny ? data : null;
        }

        private static (double[]? X, double[]? Y) ReadPoints(GraphNode node, string key)
        {
            if (!CurveFileIO.TryParsePoints(ReadText(node, key), out (double X, double Y)[]? points) || points is null)
            {
                return (null, null);
            }

            double[] x = new double[points.Length];
            double[] y = new double[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                x[i] = points[i].X;
                y[i] = points[i].Y;
            }

            return (x, y);
        }

        private static string ReadText(GraphNode node, string key) =>
            node.Parameters.TryGetValue(key, out object? value) && value is not null
                ? value.ToString() ?? string.Empty
                : string.Empty;
    }
}
