using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;
using ZedGraph;

namespace AppFramework.Rendering.Charts
{
    /// <summary>
    /// 老结构图表后端：逐行对齐老程序 <c>InitChart()</c> 的 ZedGraph 设置，
    /// 保证同一份数据渲染出的图与老程序一致（标题/轴/范围/网格/图例/颜色/符号）。
    /// <para>
    /// 属性赋值顺序刻意保留老程序顺序（Title → 轴标题 → 网格 → 范围 → 图例 → 十次幂 →
    /// 次刻度 → 逐条 AddCurve → 重写范围 + AxisChange），<b>不要</b>为了「看起来更合理」重排。
    /// </para>
    /// </summary>
    public sealed class ZedGraphCaseChartRenderer : ICaseChartRenderer
    {
        /// <summary>老程序图表画布默认尺寸（= 老工程 <c>zedGraphControl1.Size</c>）</summary>
        public const int DefaultWidth = 624;

        /// <summary>老程序图表画布默认高度</summary>
        public const int DefaultHeight = 389;

        /// <summary>渲染 DPI（96 = 1.0 倍缩放，与老程序 DrawToBitmap 的 Graphics 一致）</summary>
        private const float RenderDpi = 96f;

        /// <inheritdoc />
        public byte[] Render(CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(spec);
            ArgumentNullException.ThrowIfNull(curves);

            GraphPane pane = new()
            {
                Title = { Text = spec.Title },
            };
            ApplyFont(pane.Title.FontSpec, spec.FontFamily, (float)spec.TitleFontSize);

            pane.XAxis.Title.Text = spec.XTitle;
            ApplyFont(pane.XAxis.Title.FontSpec, spec.FontFamily, (float)spec.LegendFontSize);
            pane.YAxis.Title.Text = spec.YTitle;
            ApplyFont(pane.YAxis.Title.FontSpec, spec.FontFamily, (float)spec.LegendFontSize);

            pane.XAxis.MajorGrid.IsVisible = spec.ShowXMajorGrid;
            pane.YAxis.MajorGrid.IsVisible = spec.ShowYMajorGrid;

            pane.XAxis.Scale.Min = spec.XMin;
            pane.XAxis.Scale.Max = spec.XMax;
            pane.YAxis.Scale.Min = spec.YMin;
            pane.YAxis.Scale.Max = spec.YMax;

            ApplyFont(pane.Legend.FontSpec, spec.FontFamily, (float)spec.LegendFontSize);
            pane.Legend.Border = new Border(false, Color.Black, 10);

            pane.YAxis.Scale.IsUseTenPower = spec.UseTenPowerOnY;
            if (spec.XMinorStep is { } minorStep && minorStep > 0)
            {
                pane.XAxis.Scale.MinorStep = minorStep;
            }

            foreach (CaseChartCurveData item in curves)
            {
                token.ThrowIfCancellationRequested();
                AddCurve(pane, item);
            }

            // 老程序口径（实测）：老工程 InitChart() 里写完 -5~180 / -150~150 后，
            // AddCurve → RestoreScale + AxisChange 会把轴按数据重算，现场存档图的实际范围
            // 就是「数据范围 ± 少量留白」（例：数据 -94.7~18.8 → 图面 -100~25）。
            // 不要改成「纯 ZedGraph 自动缩放」：它会把范围撑到 -120~40 / -300~400，
            // 曲线被压扁、与老程序存档图不一致。
            pane.AxisChange();
            if (spec.AutoScaleRange && CaseChartAutoRange.TryCompute(curves, out double autoXMin, out double autoXMax, out double autoYMin, out double autoYMax))
            {
                pane.XAxis.Scale.Min = autoXMin;
                pane.XAxis.Scale.Max = autoXMax;
                pane.YAxis.Scale.Min = autoYMin;
                pane.YAxis.Scale.Max = autoYMax;
            }
            else
            {
                pane.XAxis.Scale.Min = spec.XMin;
                pane.XAxis.Scale.Max = spec.XMax;
                pane.YAxis.Scale.Min = spec.YMin;
                pane.YAxis.Scale.Max = spec.YMax;
            }

            token.ThrowIfCancellationRequested();

            // 标点在轴范围定下之后再画：标点属于标注层，不参与自适应范围
            // （否则一个远离曲线的极值点会把整条曲线压扁）
            AddMarkers(pane, spec);

            int width = spec.CanvasWidth > 0 ? spec.CanvasWidth : DefaultWidth;
            int height = spec.CanvasHeight > 0 ? spec.CanvasHeight : DefaultHeight;

            using Bitmap bitmap = pane.GetImage(width, height, RenderDpi, true);
            using MemoryStream stream = new();
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }

        /// <summary>
        /// 画测试项标注点（拐点/峰谷）：<b>只画圆点符号，不写项名文字</b>（与老程序曲线一致）。
        /// <para>
        /// 老程序的「拐点」是<b>一条独立曲线</b>（图例黑圈，points_inflectionpoint = 本次运行的点类测试项），
        /// 所以这里把标注点汇成<b>一条</b>系列、用模块在规格里声明的「拐点」曲线（
        /// <see cref="CaseChartCurve.MarkerSeriesKey"/>）的标题与符号样式画 —— 图例项与老程序一致，
        /// 不会因为逐点建曲线而出现多条图例。规格没声明这条系列时，退回逐点符号（不进图例）。
        /// </para>
        /// <para>
        /// 不筛「隐藏项」：老程序的「界面显示」复选框只控制输出列表里该项是否显示，
        /// 曲线上的拐点/峰谷照样打标 —— 批量导出老结构时必须保持同一效果。
        /// 「只标拐点/局部峰谷」的过滤在上游 <c>CaseChartMarkerCollector</c> 已做完，
        /// 能到这里的就是该打的点；值类项本来就没有标注点（<see cref="CaseChartMarker"/> 集合里不会有）。
        /// </para>
        /// </summary>
        private static void AddMarkers(GraphPane pane, CaseChartSpec spec)
        {
            IReadOnlyList<CaseChartMarker>? markers = spec.Markers;
            CaseChartCurve? series = (spec.Curves ?? []).FirstOrDefault(
                curve => string.Equals(curve.SourceKey, CaseChartCurve.MarkerSeriesKey, StringComparison.Ordinal));

            if (series is not null)
            {
                // 单系列：图例项（标题 + 黑圈）与老程序一致；无标注点时仍保留图例项（老程序图例是静态三条）
                PointPairList points = new();
                foreach (CaseChartMarker marker in markers ?? [])
                {
                    if (double.IsFinite(marker.X) && double.IsFinite(marker.Y))
                    {
                        points.Add(marker.X, marker.Y);
                    }
                }

                AddMarkerSeries(pane, series, points);
                return;
            }

            foreach (CaseChartMarker marker in markers ?? [])
            {
                if (!double.IsFinite(marker.X) || !double.IsFinite(marker.Y))
                {
                    continue;
                }

                // 未声明标注点系列：逐点建曲线（不进图例）
                PointPairList points = new();
                points.Add(marker.X, marker.Y);
                LineItem symbol = pane.AddCurve(
                    string.Empty, points, ParseColor(marker.ColorHex, Color.Black), SymbolType.Circle);
                symbol.Line.IsVisible = false;
                symbol.Symbol.Size = 6f;
                symbol.Symbol.Fill = new Fill(ParseColor(marker.ColorHex, Color.Black));
                symbol.Label.IsVisible = false;
            }
        }

        /// <summary>按规格里声明的标注点曲线样式画一条系列（不连线、只画符号，保留图例项）</summary>
        private static void AddMarkerSeries(GraphPane pane, CaseChartCurve series, PointPairList points)
        {
            Color color = ParseColor(series.Symbol?.FillColorHex ?? series.ColorHex, Color.Black);
            LineItem item = pane.AddCurve(series.Title, points, color, ParseSymbol(series.Symbol?.Shape ?? "Circle"));
            item.Line.IsVisible = false;
            item.Symbol.Size = Math.Max(1f, series.Symbol?.Size ?? 5);
            item.Symbol.Fill = new Fill(color);
            item.Label.IsVisible = true;
        }

        private static void AddCurve(GraphPane pane, CaseChartCurveData item)
        {
            CaseChartCurve curve = item.Curve;
            PointPairList points = ToPointPairList(item.Data);
            SymbolType symbolType = ParseSymbol(curve.Symbol?.Shape);

            LineItem line = pane.AddCurve(curve.Title, points, ParseColor(curve.ColorHex, Color.Black), symbolType);
            line.Line.IsVisible = curve.ShowLine;
            line.Line.Width = (float)curve.LineWidth;

            if (curve.Symbol is { } symbol)
            {
                line.Symbol.Size = Math.Max(1f, symbol.Size);
                if (symbol.FillColorHex is { Length: > 0 } fill)
                {
                    line.Symbol.Fill = new Fill(ParseColor(fill, Color.Black));
                }
            }
        }

        private static PointPairList ToPointPairList(CurveData? data)
        {
            PointPairList points = new();
            if (data is null)
            {
                return points;
            }

            for (int i = 0; i < data.Count; i++)
            {
                points.Add(data.X[i], data.Y[i]);
            }

            return points;
        }

        private static void ApplyFont(FontSpec font, string family, float size)
        {
            if (!string.IsNullOrWhiteSpace(family))
            {
                font.Family = family;
            }

            font.Size = size;
            font.IsBold = false;
            font.IsItalic = false;
            font.IsUnderline = false;
        }

        private static SymbolType ParseSymbol(string? shape)
        {
            return (shape ?? "None").Trim().ToUpperInvariant() switch
            {
                "CIRCLE" => SymbolType.Circle,
                "SQUARE" => SymbolType.Square,
                "DIAMOND" => SymbolType.Diamond,
                "TRIANGLE" => SymbolType.Triangle,
                "X" => SymbolType.XCross,
                "PLUS" => SymbolType.Plus,
                _ => SymbolType.None
            };
        }

        /// <summary>解析 "#RRGGBB"（解析失败回退给定颜色，保证不因模块笔误炸渲染）</summary>
        internal static Color ParseColor(string? hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                return fallback;
            }

            string text = hex.Trim().TrimStart('#');
            if (text.Length != 6 && text.Length != 8)
            {
                return fallback;
            }

            try
            {
                int offset = text.Length == 8 ? 2 : 0;
                int r = Convert.ToInt32(text.Substring(offset, 2), 16);
                int g = Convert.ToInt32(text.Substring(offset + 2, 2), 16);
                int b = Convert.ToInt32(text.Substring(offset + 4, 2), 16);
                return Color.FromArgb(r, g, b);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
            {
                return fallback;
            }
        }
    }
}
