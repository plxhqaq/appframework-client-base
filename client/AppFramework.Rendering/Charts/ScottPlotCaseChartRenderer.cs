using System.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;
using ScottPlot;
using ScottPlot.Plottables;
using ScottColor = ScottPlot.Color;

namespace AppFramework.Rendering.Charts
{
    /// <summary>
    /// 新结构图表后端：ScottPlot 离屏渲染（<b>直接写流</b>，不经临时文件中转、不依赖 Dispatcher）。
    /// <para>
    /// 只求「新结构自身风格稳定可复现」，不追求与老程序一致（老结构走 <see cref="ZedGraphCaseChartRenderer"/>）。
    /// </para>
    /// </summary>
    public sealed class ScottPlotCaseChartRenderer : ICaseChartRenderer
    {
        /// <summary>新结构图表默认宽度（与离屏数据面板 1280×720 同口径）</summary>
        public const int DefaultWidth = 1280;

        /// <summary>新结构图表默认高度</summary>
        public const int DefaultHeight = 720;

        /// <inheritdoc />
        public byte[] Render(CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(spec);
            ArgumentNullException.ThrowIfNull(curves);

            Plot plot = new();
            plot.Axes.Title.Label.Text = spec.Title;
            plot.Axes.Title.IsVisible = spec.Title.Length > 0;
            plot.Axes.Title.Label.FontSize = (float)spec.TitleFontSize;
            plot.Axes.Bottom.Label.Text = spec.XTitle;
            plot.Axes.Left.Label.Text = spec.YTitle;
            plot.Legend.FontSize = (float)spec.LegendFontSize;
            if (!string.IsNullOrWhiteSpace(spec.FontFamily))
            {
                plot.Axes.Title.Label.FontName = spec.FontFamily;
                plot.Legend.FontName = spec.FontFamily;
            }

            if (spec.ShowXMajorGrid && spec.ShowYMajorGrid)
            {
                plot.ShowGrid();
            }
            else
            {
                plot.HideGrid();
            }

            foreach (CaseChartCurveData item in curves)
            {
                token.ThrowIfCancellationRequested();
                if (item.Data is null || item.Data.IsEmpty)
                {
                    continue;
                }

                double[] xs = new double[item.Data.Count];
                double[] ys = new double[item.Data.Count];
                Array.Copy(item.Data.X, xs, item.Data.Count);
                Array.Copy(item.Data.Y, ys, item.Data.Count);

                Scatter scatter = plot.Add.Scatter(xs, ys);
                scatter.LegendText = item.Curve.Title;
                scatter.Color = ToScottColor(item.Curve.ColorHex);
                scatter.LineWidth = item.Curve.ShowLine ? (float)item.Curve.LineWidth : 0f;
                scatter.MarkerSize = item.Curve.Symbol is { } symbol ? Math.Max(0f, symbol.Size) : 0f;
            }

            plot.ShowLegend();
            // 自适应范围：让整条曲线都在图内（固定范围是「无数据时的兜底」）
            if (!spec.AutoScaleRange
                || !CaseChartAutoRange.TryCompute(curves, out double autoXMin, out double autoXMax, out double autoYMin, out double autoYMax))
            {
                autoXMin = spec.XMin;
                autoXMax = spec.XMax;
                autoYMin = spec.YMin;
                autoYMax = spec.YMax;
            }

            plot.Axes.SetLimits(autoXMin, autoXMax, autoYMin, autoYMax);

            token.ThrowIfCancellationRequested();

            int width = spec.CanvasWidth > 0 ? spec.CanvasWidth : DefaultWidth;
            int height = spec.CanvasHeight > 0 ? spec.CanvasHeight : DefaultHeight;

            using MemoryStream stream = new();
            stream.Write(plot.GetImageBytes(width, height, ImageFormat.Png));
            return stream.ToArray();
        }

        /// <summary>解析 "#RRGGBB"（解析失败回退黑色）</summary>
        private static ScottColor ToScottColor(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                return Colors.Black;
            }

            string text = hex.Trim();
            return ScottColor.FromHex(text.StartsWith('#') ? text : "#" + text);
        }
    }
}
