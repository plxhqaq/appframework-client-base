using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Forms;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Rendering.Charts;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;
using Sunny.UI;
using WinFormsApplication = System.Windows.Forms.Application;

namespace AppFramework.Rendering.Panels
{
    /// <summary>
    /// 老结构整机工位面板合成器：用<b>真实 WinForms + SunnyUI 控件</b>离屏 <c>DrawToBitmap</c>
    /// 复刻老程序工位页（<c>panel_workstation_N</c>，631×928）。
    /// <para>
    /// 为什么必须用同款控件：老程序的按钮/输入框/下拉框是 SunnyUI 控件（圆角、填充色、
    /// 边框色、下拉箭头都是控件自绘的），原生 WinForms 控件画出来是「扁平系统风」，
    /// 与老程序截图一眼就能区分。字体度量、控件内边距、comctl32 v6 主题同理。
    /// </para>
    /// <para>
    /// 两张表格（档案细节 / 测试项结果）也不是 DataGridView：老程序用
    /// <c>RedrawingPanelUtils</c> 把每个单元格画成一个 <c>UILabel</c>（表头行 + 数据行，
    /// 逐列累加「宽-1」、逐行累加「高-1」）。本类按同一算法复刻，列定义见
    /// <see cref="StationPanelTables"/>。
    /// </para>
    /// <para>
    /// <c>DrawToBitmap</c> 与 comctl32 主题都需要 STA：本类内部自建 STA 线程并 <c>Join</c>，
    /// 不依赖调用方线程模型（批量导出跑在 <c>Task.Run</c> 里也能工作）。
    /// </para>
    /// </summary>
    public static class LegacyWinFormsPanelCompositor
    {
        /// <summary>老程序表格单元格的边框色（BorderStyle.FixedSingle = SystemColors.WindowFrame）</summary>
        private static readonly Color TableBorderColor = SystemColors.WindowFrame;

        private static int _visualStylesApplied;

        /// <summary>
        /// 按模板合成整机面板图。
        /// </summary>
        /// <param name="template">面板模板</param>
        /// <param name="placeholders">占位符值表</param>
        /// <param name="payload">持久化载荷（测试项列表与结果来自这里）</param>
        /// <param name="chartPng">图表 PNG（贴到 Kind=Chart 的元素矩形内；null → 该区域留空）</param>
        /// <param name="sourceBackdropPath">源面板图路径（仅 Kind=SourceBackdrop 使用，默认不启用）</param>
        /// <param name="warnings">非致命问题收集器（已本地化文案）</param>
        /// <param name="token">取消令牌</param>
        public static byte[] Render(
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            PersistencePayload payload,
            byte[]? chartPng,
            string? sourceBackdropPath,
            IList<string>? warnings,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(template);
            ArgumentNullException.ThrowIfNull(placeholders);
            ArgumentNullException.ThrowIfNull(payload);

            return RunSta(() => RenderCore(template, placeholders, payload, chartPng, sourceBackdropPath, warnings, token));
        }

        private static byte[] RenderCore(
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            PersistencePayload payload,
            byte[]? chartPng,
            string? sourceBackdropPath,
            IList<string>? warnings,
            CancellationToken token)
        {
            using Bitmap canvas = new(template.Width, template.Height);
            Color panelBackColor = ParseColor(template.BackColorHex, Color.White);
            // 单次渲染共用的字体缓存：同一字号/样式的 Font 只建一份，结束时统一释放
            using FontCache fonts = new();
            using Panel root = new()
            {
                // 老程序面板为 Panel，BackColor 取模板声明值
                BackColor = panelBackColor,
                Size = new Size(template.Width, template.Height),
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                Location = Point.Empty
            };

            using MemoryStream? chartStream = chartPng is null ? null : new MemoryStream(chartPng);
            using Image? chartImage = chartStream is null ? null : Image.FromStream(chartStream);

            List<Rectangle> tableCells = [];
            List<(Image Image, Rectangle Bounds)> imageOverlays = [];
            // 输入类控件（UITextBox/UIComboBox）不走控件树：只记下元素与绝对矩形，整图落定后自绘
            List<(StationPanelElement Element, Rectangle Bounds)> inputElements = [];
            BuildElements(
                root, template, template.Elements, placeholders, payload, chartImage,
                sourceBackdropPath, panelBackColor, tableCells, imageOverlays, inputElements, fonts,
                warnings, token, Point.Empty);

            // 先量好布局再截图（未挂到窗体上的控件需要显式 CreateControl/PerformLayout 才有正确坐标）
            root.PerformLayout();
            CreateHandles(root);
            token.ThrowIfCancellationRequested();
            root.DrawToBitmap(canvas, new Rectangle(0, 0, template.Width, template.Height));

            // 输入框/下拉框自绘回贴（见 DrawInputControls 的说明：DrawToBitmap 对它们不可靠）
            DrawInputControls(canvas, inputElements, template, placeholders, fonts);

            // 内嵌图片（工位右上角绿色√）在落图后统一贴；表格边框同理
            DrawImageOverlays(canvas, imageOverlays);

            // 表格边框在整幅图落定后统一补画：SunnyUI 的 UILabel 不自带 FixedSingle，
            // 老程序的单元格边框是 WinForms 控件边框，1px WindowFrame，画在单元格矩形上。
            DrawTableBorders(canvas, tableCells);

            // 兜底自检：自绘是确定性的，画完还缺边说明整块被其他绘制盖住了 → 只告警，不重试掩盖
            EnsureInputFramesPainted(canvas, inputElements, warnings);

            using MemoryStream output = new();
            canvas.Save(output, ImageFormat.Png);
            return output.ToArray();
        }

        private static void BuildElements(
            Control parent,
            StationPanelTemplate template,
            IReadOnlyList<StationPanelElement>? elements,
            IReadOnlyDictionary<string, string> placeholders,
            PersistencePayload payload,
            Image? chartImage,
            string? sourceBackdropPath,
            Color panelBackColor,
            List<Rectangle> tableCells,
            List<(Image Image, Rectangle Bounds)> imageOverlays,
            List<(StationPanelElement Element, Rectangle Bounds)> inputElements,
            FontCache fonts,
            IList<string>? warnings,
            CancellationToken token,
            Point offset)
        {
            foreach (StationPanelElement element in elements ?? [])
            {
                token.ThrowIfCancellationRequested();
                Rectangle bounds = new(element.X, element.Y, Math.Max(0, element.Width), Math.Max(0, element.Height));

                switch (element.Kind.ToUpperInvariant())
                {
                    case "UILABEL":
                        parent.Controls.Add(BuildUiLabel(element, template, placeholders, panelBackColor, bounds, fonts));
                        break;

                    case "UIBUTTON":
                        parent.Controls.Add(BuildUiButton(element, template, placeholders, warnings, bounds, fonts));
                        break;

                    case "UITEXTBOX":
                    case "UICOMBOBOX":
                        // 输入类控件不建控件：DrawToBitmap（WM_PRINT + PRF_CHILDREN）对 SunnyUI 派生的
                        // UITextBox/UIComboBox 本体时灵时不灵（只有上边框 / 整块空白），现场已稳定复现。
                        // 改为只记矩形，整图落定后自己画（见 DrawInputControls）。
                        inputElements.Add((element, new Rectangle(offset.X + bounds.X, offset.Y + bounds.Y, bounds.Width, bounds.Height)));
                        break;

                    case "LABEL":
                        parent.Controls.Add(BuildLabel(element, template, placeholders, warnings, bounds, fonts));
                        break;

                    case "TEXTBOX":
                        parent.Controls.Add(BuildTextBox(element, placeholders, bounds));
                        break;

                    case "BUTTON":
                        parent.Controls.Add(BuildButton(element, template, placeholders, warnings, bounds, fonts));
                        break;

                    case "PICTUREBOX":
                        // 老程序 RefreshQRCode：选中工位贴 Properties.Resources.image_select_success（绿色√），
                        // 未选中才画工位识别码二维码。导出侧没有识别码，但截图里那格恒为绿色√，故贴同一张图。
                        parent.Controls.Add(BuildPictureBox(element, bounds, panelBackColor));
                        AddImageOverlay(element, bounds, imageOverlays);
                        break;

                    case "CHART":
                        // 图表也走「落图后贴」（不设 PictureBox.Image）：
                        // DrawToBitmap 内部的 OnPrint → PictureBox.OnPaint 不受我们控制，并发导出时
                        // GDI+ 会在 Image.get_RawFormat 上抛「Object is currently in use elsewhere」弹窗；
                        // 统一在 ImageOverlayGate 锁内贴，才能把「图片 + 绘制」一起串行化。
                        parent.Controls.Add(BuildPictureBox(element, bounds, panelBackColor));
                        if (chartImage is not null && !bounds.IsEmpty)
                        {
                            imageOverlays.Add((chartImage, bounds));
                        }

                        break;

                    case "BORDER":
                        parent.Controls.Add(BuildPanel(element, template, bounds, BorderStyle.FixedSingle, panelBackColor, fonts));
                        break;

                    case "PANEL":
                        Panel panel = BuildPanel(element, template, bounds, ParseBorderStyle(element.BorderStyle), panelBackColor, fonts);
                        parent.Controls.Add(panel);
                        if (!string.IsNullOrWhiteSpace(element.Table))
                        {
                            BuildTable(panel, element, template, placeholders, payload, bounds, tableCells, fonts);
                        }

                        // 子元素坐标是相对容器的，自绘输入框需要绝对坐标 → 累加上父容器的偏移
                        Point childOffset = new(offset.X + bounds.X, offset.Y + bounds.Y);
                        BuildElements(panel, template, element.Children, placeholders, payload, chartImage,
                            sourceBackdropPath, panelBackColor, tableCells, imageOverlays, inputElements, fonts,
                            warnings, token, childOffset);
                        break;

                    case "SOURCEBACKDROP":
                        parent.Controls.Add(BuildSourceBackdrop(element, bounds, sourceBackdropPath, warnings));
                        break;

                    default:
                        // 解析阶段已拦截未知类型；这里只作防御
                        break;
                }
            }
        }

        // ── SunnyUI 控件（老程序工位页的实际控件） ─────────────────────────────

        /// <summary>
        /// SunnyUI 标签（老程序 uiLabel / la_level / la_outcome / 表格单元格都是 UILabel）。
        /// </summary>
        private static UILabel BuildUiLabel(
            StationPanelElement element,
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            Color panelBackColor,
            Rectangle bounds,
            FontCache fonts)
        {
            UILabel label = new()
            {
                Name = element.Name,
                AutoSize = false,
                Bounds = bounds,
                Text = StationPanelText.Substitute(element.Text, placeholders, null),
                TextAlign = ParseTextAlign(element.TextAlign),
                Font = BuildFont(element, template, fonts),
                ForeColor = ParseColor(StationPanelText.Substitute(element.ForeColorHex, placeholders, null), Color.Black),
                // 老程序这些标签的 BackColor 是 Transparent；离屏合成时用面板背色等价
                // （透明背景在 DrawToBitmap 里会留下黑块，且面板本身就是不透明底色）
                BackColor = Opaque(ParseColor(StationPanelText.Substitute(element.BackColorHex, placeholders, null), panelBackColor), panelBackColor)
            };

            return label;
        }

        /// <summary>透明 → 用父容器背色（离屏合成时透明背景不可靠）</summary>
        private static Color Opaque(Color color, Color fallback)
        {
            return color.A == 0 ? fallback : color;
        }

        private static UIButton BuildUiButton(
            StationPanelElement element,
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            IList<string>? warnings,
            Rectangle bounds,
            FontCache fonts)
        {
            return new UIButton
            {
                Name = element.Name,
                Bounds = bounds,
                Font = BuildFont(element, template, fonts),
                Text = StationPanelText.Substitute(element.Text, placeholders, warnings),
                ForeColor = ParseColor(element.ForeColorHex, Color.White)
            };
        }

        // ── 输入类控件自绘（UITextBox / UIComboBox） ────────────────────────

        /// <summary>输入类控件默认边框色（SunnyUI 控件默认值；模板通常显式声明 #ADB2B5）</summary>
        private static readonly Color DefaultInputRectColor = Color.FromArgb(173, 178, 181);

        /// <summary>输入类控件文字色（老程序截图像素实测 #303030）</summary>
        private static readonly Color InputTextColor = Color.FromArgb(48, 48, 48);

        /// <summary>文字左内边距（老程序实测：控件 x=132 时文字起于 138）</summary>
        private const int InputTextLeftInset = 6;

        /// <summary>下拉框右侧给箭头预留的宽度（老程序箭头居中于右边框内 15px，半宽 5）</summary>
        private const int ComboArrowReserved = 30;

        /// <summary>
        /// 自绘输入框 / 下拉框（在整树 <c>DrawToBitmap</c> 之后、贴图之前调用）。
        /// <para>
        /// 为什么不靠 <c>DrawToBitmap</c>：它走 <c>WM_PRINT</c>（带 <c>PRF_CHILDREN</c>），
        /// SunnyUI 的 <c>UITextBox</c>/<c>UIComboBox</c> 本体（背景 + 边框）在离屏打印时<b>不可靠</b>——
        /// 现场图里表现为「下拉框只剩文字和箭头」「SN 框整块空白」「下边框缺一大截」，
        /// 且时有时无（同一批 300 条里有几条对几条错），无法靠调整时序根治。
        /// 自绘的边框色/线宽与老程序完全一致（模板 RectColorHex、1px），但不再依赖控件自绘。
        /// </para>
        /// <para>
        /// 绘制顺序：底色（盖住控件树残留）→ 边框 → 文字 → 下拉箭头。
        /// 文字为空时只画底色 + 边框（老程序 SN 框 <c>ShowText=false</c>，序列号只出现在 Detail 表，
        /// 所以这里<b>不得</b>拿 SerialNumber 回填）。
        /// </para>
        /// </summary>
        private static void DrawInputControls(
            Bitmap canvas,
            IReadOnlyList<(StationPanelElement Element, Rectangle Bounds)> inputs,
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            FontCache fonts)
        {
            if (inputs.Count == 0)
            {
                return;
            }

            using Graphics graphics = Graphics.FromImage(canvas);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            foreach ((StationPanelElement element, Rectangle bounds) in inputs)
            {
                if (bounds.Width <= 1 || bounds.Height <= 1)
                {
                    continue;
                }

                bool isCombo = string.Equals(element.Kind, "UIComboBox", StringComparison.OrdinalIgnoreCase);
                Color rectColor = ParseColor(element.RectColorHex, DefaultInputRectColor);

                // 1. 底色：整块盖实，把 DrawToBitmap 在这块留下的空白/半成品盖掉
                Color fill = isCombo ? ParseColor(element.FillColorHex, Color.White) : Color.White;
                using (SolidBrush background = new(fill))
                {
                    graphics.FillRectangle(background, bounds);
                }

                // 2. 边框：模板声明的 RectColor、1px；RadiusSides=None 走方角（老程序下拉框/SN 框均为方角）
                using (Pen border = new(rectColor))
                {
                    if (string.Equals(element.RadiusSides, "None", StringComparison.OrdinalIgnoreCase))
                    {
                        graphics.DrawRectangle(border, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
                    }
                    else
                    {
                        // 未声明 None 时按 SunnyUI 默认圆角（半径 5）画，避免方角圆角满屏不一致
                        using GraphicsPath path = CreateRoundedPath(bounds, 5);
                        graphics.DrawPath(border, path);
                    }
                }

                // 3. 文字：字体与表格共用缓存，垂直居中，左起点 = 左边框 + 6px
                string text = StationPanelText.Substitute(element.Text, placeholders, null);
                if (text.Length > 0)
                {
                    int left = bounds.X + InputTextLeftInset;
                    int right = bounds.Right - (isCombo ? ComboArrowReserved : InputTextLeftInset);
                    Rectangle textRect = new(left, bounds.Y, Math.Max(0, right - left), bounds.Height);
                    using StringFormat format = new()
                    {
                        Alignment = ToStringAlignment(element.TextAlign),
                        LineAlignment = StringAlignment.Center,
                        FormatFlags = StringFormatFlags.NoWrap,
                        Trimming = StringTrimming.EllipsisCharacter
                    };
                    using SolidBrush brush = new(InputTextColor);
                    Font font = BuildFont(element, template, fonts);
                    graphics.DrawString(text, font, brush, textRect, format);
                }

                // 4. 下拉箭头：V 形两条 2px 斜线（老程序实测：跨度 11×7，形状/颜色跟 RectColor）
                if (isCombo)
                {
                    DrawComboArrow(graphics, bounds, rectColor);
                }
            }
        }

        /// <summary>下拉框箭头：V 形两条斜线，中心在右边框内 15px、垂直中心</summary>
        private static void DrawComboArrow(Graphics graphics, Rectangle bounds, Color color)
        {
            float centerX = bounds.Right - 15f;
            float centerY = bounds.Top + (bounds.Height / 2f);
            using Pen pen = new(color, 2f) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
            graphics.DrawLine(pen, centerX - 5f, centerY - 3f, centerX, centerY + 3f);
            graphics.DrawLine(pen, centerX, centerY + 3f, centerX + 5f, centerY - 3f);
        }

        /// <summary>圆角矩形路径（SunnyUI 默认半径 5）</summary>
        private static GraphicsPath CreateRoundedPath(Rectangle bounds, int radius)
        {
            int diameter = radius * 2;
            GraphicsPath path = new();
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter - 1, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter - 1, bounds.Bottom - diameter - 1, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter - 1, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static StringAlignment ToStringAlignment(string? textAlign)
        {
            return ParseTextAlign(textAlign) switch
            {
                ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter => StringAlignment.Center,
                ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => StringAlignment.Far,
                _ => StringAlignment.Near
            };
        }

        /// <summary>
        /// 兜底自检：逐控件采样四条边（上下各一行、左右各一列），某条边连续缺失超过 2px 就告警。
        /// 只告警不重试：自绘路径是确定性的，真缺边说明整块被其他绘制盖了，要直接定位而不是掩盖。
        /// </summary>
        private static void EnsureInputFramesPainted(
            Bitmap canvas,
            IReadOnlyList<(StationPanelElement Element, Rectangle Bounds)> inputs,
            IList<string>? warnings)
        {
            if (inputs.Count == 0 || warnings is null)
            {
                return;
            }

            foreach ((StationPanelElement element, Rectangle bounds) in inputs)
            {
                if (bounds.Width <= 2 || bounds.Height <= 2)
                {
                    continue;
                }

                Color rectColor = ParseColor(element.RectColorHex, DefaultInputRectColor);
                bool broken =
                    EdgeHasGap(canvas, bounds.Left, bounds.Top, bounds.Width, vertical: false, rectColor)
                    || EdgeHasGap(canvas, bounds.Left, bounds.Bottom - 1, bounds.Width, vertical: false, rectColor)
                    || EdgeHasGap(canvas, bounds.Left, bounds.Top, bounds.Height, vertical: true, rectColor)
                    || EdgeHasGap(canvas, bounds.Right - 1, bounds.Top, bounds.Height, vertical: true, rectColor);

                if (broken)
                {
                    warnings.Add(string.Format(
                        CultureInfo.CurrentCulture,
                        LanguageManager.Instance["PRV_BatchWarnPanelInputFrameFormat"],
                        element.Name));
                }
            }
        }

        /// <summary>沿一条边采样，连续 3px 与边框色不匹配即视为该边缺失</summary>
        private static bool EdgeHasGap(Bitmap canvas, int x, int y, int length, bool vertical, Color expected)
        {
            if (x < 0 || y < 0 || x >= canvas.Width || y >= canvas.Height)
            {
                return true;
            }

            int gap = 0;
            int maxX = vertical ? x : Math.Min(x + length - 1, canvas.Width - 1);
            int maxY = vertical ? Math.Min(y + length - 1, canvas.Height - 1) : y;
            for (int i = 0; ; i++)
            {
                int px = vertical ? x : x + i;
                int py = vertical ? y + i : y;
                if (px > maxX || py > maxY)
                {
                    break;
                }

                Color pixel = canvas.GetPixel(px, py);
                bool matches = Math.Abs(pixel.R - expected.R) <= 40
                    && Math.Abs(pixel.G - expected.G) <= 40
                    && Math.Abs(pixel.B - expected.B) <= 40;
                gap = matches ? 0 : gap + 1;
                if (gap > 2)
                {
                    return true;
                }
            }

            return false;
        }

        // ── 原生 WinForms 控件（保留给未定制颜色的场合） ───────────────────────

        private static Label BuildLabel(
            StationPanelElement element,
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            IList<string>? warnings,
            Rectangle bounds,
            FontCache fonts)
        {
            Label label = new()
            {
                Name = element.Name,
                // AutoSize=false + 显式 Size + 显式 TextAlign：不写就会被自动撑开，文字位置与老程序不同
                AutoSize = false,
                Bounds = bounds,
                Text = StationPanelText.Substitute(element.Text, placeholders, warnings),
                TextAlign = ParseTextAlign(element.TextAlign),
                Font = BuildFont(element, template, fonts),
                ForeColor = ParseColor(element.ForeColorHex, Color.Black),
                BorderStyle = ParseBorderStyle(element.BorderStyle)
            };

            if (element.BackColorHex is { Length: > 0 })
            {
                label.BackColor = ParseColor(element.BackColorHex, Color.Transparent);
            }

            return label;
        }

        private static TextBox BuildTextBox(
            StationPanelElement element, IReadOnlyDictionary<string, string> placeholders, Rectangle bounds)
        {
            return new TextBox
            {
                Name = element.Name,
                Bounds = bounds,
                ReadOnly = true,
                BorderStyle = ParseBorderStyle(element.BorderStyle),
                TextAlign = ParseHorizontalAlignment(element.TextAlign),
                Text = StationPanelText.Substitute(element.Text, placeholders, null)
            };
        }

        private static Button BuildButton(
            StationPanelElement element,
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            IList<string>? warnings,
            Rectangle bounds,
            FontCache fonts)
        {
            return new Button
            {
                Name = element.Name,
                Bounds = bounds,
                Font = BuildFont(element, template, fonts),
                Text = StationPanelText.Substitute(element.Text, placeholders, warnings),
                ForeColor = ParseColor(element.ForeColorHex, Color.Black)
            };
        }

        private static PictureBox BuildPictureBox(
            StationPanelElement element, Rectangle bounds, Color panelBackColor)
        {
            // 不设 Image：图片一律在整图落定后经 ImageOverlayGate 贴（见 DrawImageOverlays），
            // 避开 DrawToBitmap 内部 OnPrint → PictureBox.OnPaint 的并发 GDI+ 冲突。
            return new PictureBox
            {
                Name = element.Name,
                Bounds = bounds,
                SizeMode = PictureBoxSizeMode.StretchImage,
                BackColor = Opaque(ParseColor(element.BackColorHex, panelBackColor), panelBackColor),
                BorderStyle = ParseBorderStyle(element.BorderStyle)
            };
        }

        /// <summary>内嵌图片资源的逻辑名前缀（与 csproj 的 EmbeddedResource LogicalName 一致）</summary>
        private const string EmbeddedImagePrefix = "AppFramework.Rendering.Assets.";

        /// <summary>
        /// 已加载的内嵌图片（进程内缓存，不释放）。
        /// <para>
        /// 每张图只解码一次，避免批量导出时逐条重解码 1328×1328 的原图。
        /// 注意：GDI+ 的 Image 不是线程安全的，共享图只能在 <see cref="ImageOverlayGate"/> 锁内画。
        /// </para>
        /// </summary>
        private static readonly Dictionary<string, Image?> EmbeddedImages = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 共享内嵌图的绘制锁。
        /// <para>
        /// 为什么需要：批量导出是并发的，两个线程同时画同一张缓存图，GDI+ 会抛
        /// 「Object is currently in use elsewhere」（现场见过）。老程序是单线程 UI，
        /// 共享 <c>Properties.Resources</c> 没这个问题；我们不是。
        /// </para>
        /// </summary>
        private static readonly object ImageOverlayGate = new();

        /// <summary>
        /// 登记一个「落图后要贴的内嵌图片」。
        /// <para>
        /// 不走 <c>PictureBox.Image</c>：那样画发生在 <c>DrawToBitmap</c> 里，我们无法包锁，
        /// 并发导出必炸；统一在整图落定后自己贴，就能把「共享图 + 绘制」一起串行化。
        /// </para>
        /// </summary>
        private static void AddImageOverlay(
            StationPanelElement element, Rectangle bounds, List<(Image Image, Rectangle Bounds)> overlays)
        {
            Image? image = ResolveEmbeddedImage(element.ImageResource);
            if (image is not null)
            {
                overlays.Add((image, bounds));
            }
        }

        /// <summary>
        /// 把登记的内嵌图片贴到画布（在 <c>DrawToBitmap</c> 之后）。
        /// </summary>
        private static void DrawImageOverlays(Bitmap canvas, List<(Image Image, Rectangle Bounds)> overlays)
        {
            if (overlays.Count == 0)
            {
                return;
            }

            lock (ImageOverlayGate)
            {
                using Graphics graphics = Graphics.FromImage(canvas);
                foreach ((Image image, Rectangle bounds) in overlays)
                {
                    // 老程序 PictureBox.SizeMode = StretchImage → 整张图拉满控件矩形
                    graphics.DrawImage(image, bounds);
                }
            }
        }

        /// <summary>
        /// 取模板声明的内嵌图片（如老程序 <c>Properties.Resources.image_select_success</c>）。
        /// 资源缺失返回 null：导出不能因为少一张装饰图而失败（有单测钉住该图真的画出来了）。
        /// </summary>
        private static Image? ResolveEmbeddedImage(string? resourceName)
        {
            if (string.IsNullOrWhiteSpace(resourceName))
            {
                return null;
            }

            lock (EmbeddedImages)
            {
                if (EmbeddedImages.TryGetValue(resourceName, out Image? cached))
                {
                    return cached;
                }

                Image? image = null;
                using Stream? stream = typeof(LegacyWinFormsPanelCompositor).Assembly
                    .GetManifestResourceStream(EmbeddedImagePrefix + resourceName);
                if (stream is not null)
                {
                    // Image.FromStream 要求流在图片生命周期内一直有效 → 解成独立 Bitmap
                    using MemoryStream buffer = new();
                    stream.CopyTo(buffer);
                    buffer.Position = 0;
                    using Image decoded = Image.FromStream(buffer);
                    image = new Bitmap(decoded);
                }

                EmbeddedImages[resourceName] = image;
                return image;
            }
        }

        private static Panel BuildPanel(
            StationPanelElement element,
            StationPanelTemplate template,
            Rectangle bounds,
            BorderStyle borderStyle,
            Color panelBackColor,
            FontCache fonts)
        {
            return new Panel
            {
                Name = element.Name,
                Bounds = bounds,
                BackColor = ParseColor(element.BackColorHex, panelBackColor),
                BorderStyle = borderStyle,
                Font = BuildFont(element, template, fonts)
            };
        }

        // ── 老程序自绘表格（RedrawingPanelUtils 同算法） ───────────────────────

        private static void BuildTable(
            Panel container,
            StationPanelElement element,
            StationPanelTemplate template,
            IReadOnlyDictionary<string, string> placeholders,
            PersistencePayload payload,
            Rectangle bounds,
            List<Rectangle> tableCells,
            FontCache fonts)
        {
            bool isDetail = string.Equals(element.Table, StationPanelTables.DetailKind, StringComparison.OrdinalIgnoreCase);
            IReadOnlyList<StationPanelTableColumn> columns = isDetail
                ? StationPanelTables.Detail
                : StationPanelTables.Archive;

            // 单元格背色 = 容器背色（老程序的 UILabel 没设 BackColor → 继承 Panel）
            using Bitmap measureBitmap = new(1, 1);
            using Graphics measure = Graphics.FromImage(measureBitmap);
            TablePaint paint = new(measure, container.BackColor, fonts);

            // 表头行：y=0，逐列累加「宽-1」（与老程序 RedrawingPanelUtils 完全一致）
            int x = 0;
            Dictionary<string, int> columnX = new(StringComparer.Ordinal);
            Dictionary<string, int> nextRowY = new(StringComparer.Ordinal);
            foreach (StationPanelTableColumn column in columns)
            {
                columnX[column.Key] = x;
                nextRowY[column.Key] = 0;
                if (!column.Visible)
                {
                    continue;
                }

                container.Controls.Add(CreateTableCell(
                    paint, $"{element.Name}_{column.Key}header", new Rectangle(x, 0, column.Width, column.Height), column.Header));
                tableCells.Add(new Rectangle(bounds.X + x, bounds.Y, column.Width, column.Height));
                x += column.Width - 1;
            }

            // 表头行之后，每个可见列的数据行起点 = 高-1
            foreach (StationPanelTableColumn column in columns)
            {
                if (column.Visible)
                {
                    nextRowY[column.Key] = column.Height - 1;
                }
            }

            if (isDetail)
            {
                AddDetailRow(paint, container, element, columns, columnX, nextRowY, placeholders, bounds, tableCells);
                return;
            }

            AddArchiveRows(paint, container, element, columns, columnX, nextRowY, payload, bounds, tableCells);
        }

        /// <summary>Detail 表的数据行：产品序列号 + 序号（老程序 RefreshDetail 同源）</summary>
        private static void AddDetailRow(
            TablePaint paint,
            Panel container,
            StationPanelElement element,
            IReadOnlyList<StationPanelTableColumn> columns,
            IReadOnlyDictionary<string, int> columnX,
            IReadOnlyDictionary<string, int> rowY,
            IReadOnlyDictionary<string, string> placeholders,
            Rectangle bounds,
            List<Rectangle> tableCells)
        {
            foreach (StationPanelTableColumn column in columns)
            {
                if (!column.Visible)
                {
                    continue;
                }

                string text = column.Key switch
                {
                    "detailLabel_arcschemecode_" => placeholders.TryGetValue("SerialNumber", out string? sn) ? sn : "-",
                    "detailLabel_repeatnum_" => placeholders.TryGetValue("RepeatNumber", out string? repeat) ? repeat : "无",
                    _ => "-"
                };

                // 老程序 Detail 表的数据格不做判结果变色，统一用列配置的深灰色
                container.Controls.Add(CreateTableCell(
                    paint,
                    $"{element.Name}_{column.Key}1",
                    new Rectangle(columnX[column.Key], rowY[column.Key], column.Width, column.Height),
                    text));
                tableCells.Add(new Rectangle(
                    bounds.X + columnX[column.Key], bounds.Y + rowY[column.Key], column.Width, column.Height));
            }
        }

        /// <summary>
        /// Archive 表的数据行：每个测试项一行（No./测试名称/扭矩/角度/等级/判断）。
        /// 超出容器高度的行不再画（老程序会画出来被 Panel 自然裁掉；但本类的边框是整幅图落定后
        /// 统一补画的，超出容器的单元格会把边框画到容器外，所以必须按容器高度截断）。
        /// </summary>
        private static void AddArchiveRows(
            TablePaint paint,
            Panel container,
            StationPanelElement element,
            IReadOnlyList<StationPanelTableColumn> columns,
            IReadOnlyDictionary<string, int> columnX,
            IReadOnlyDictionary<string, int> rowY,
            PersistencePayload payload,
            Rectangle bounds,
            List<Rectangle> tableCells)
        {
            int rowHeight = columns.Count > 0 ? columns[0].Height : 40;
            int index = 0;
            foreach (TestItemResult item in payload.ItemResults)
            {
                if (item.IsHidden)
                {
                    continue;
                }

                // 行起点 = 表头之后累加「高-1」；超出容器高度就不再画（见方法注释：边框是后画的）
                int top = (rowHeight - 1) + (index * (rowHeight - 1));
                if (top + rowHeight > bounds.Height)
                {
                    break;
                }

                foreach (StationPanelTableColumn column in columns)
                {
                    if (!column.Visible)
                    {
                        continue;
                    }

                    (string text, Color foreColor, Color? backColor) = FormatArchiveCell(column.Key, item, index);
                    container.Controls.Add(CreateTableCell(
                        paint,
                        $"{element.Name}_{column.Key}{index + 1}",
                        new Rectangle(columnX[column.Key], top, column.Width, column.Height),
                        text,
                        foreColor,
                        backColor));
                    tableCells.Add(new Rectangle(
                        bounds.X + columnX[column.Key], bounds.Y + top, column.Width, column.Height));
                }

                index++;
            }
        }

        /// <summary>
        /// 单元格内容与颜色（对齐老程序 RefreshCalculate：扭矩/角度 只要参与判定就 OK 绿 / NG 红，
        /// 判断列 OK 绿 / NG 红，等级取分级配置的前景/背景色）。
        /// internal：单测直接钉「值类项两列同填、点类项取 Y/X」的口径（经 InternalsVisibleTo）。
        /// </summary>
        internal static (string Text, Color ForeColor, Color? BackColor) FormatArchiveCell(
            string key, TestItemResult item, int index)
        {
            Color normal = ParseColor(StationPanelTables.ForeColorHex, Color.Black);
            Color okColor = Color.Green;
            Color ngColor = Color.Red;
            switch (key)
            {
                case "archiveLabel_no_":
                    return ((index + 1).ToString(CultureInfo.InvariantCulture), normal, null);

                case "archiveLabel_la_":
                    return (item.ItemName, normal, null);

                case "archiveLabel_tor_":
                    // 老程序口径：扭矩列 = 标注点 Y；纯值项（无标注点）两列同填补偿值
                    return FormatNumeric(LegacyAxisValues.Load(item), item, normal, okColor, ngColor);

                case "archiveLabel_deg_":
                    // 角度列 = 标注点 X；不能用 XValue——只输出 Y 的点类项 XValue 为 null，
                    // 而老程序这条曲线上每个测试项都同时给出扭矩与角度两个值
                    return FormatNumeric(LegacyAxisValues.Angle(item), item, normal, okColor, ngColor);

                case "archiveLabel_level_":
                    return (
                        string.IsNullOrWhiteSpace(item.Level) ? "-" : item.Level!,
                        ParseColor(item.LevelTextColor, normal),
                        string.IsNullOrWhiteSpace(item.LevelBackgroundColor) ? null : ParseColor(item.LevelBackgroundColor, normal));

                case "archiveLabel_ng_":
                    // 老程序无 N/A 语义：未判定项一律按 NG 出（与老结构 CSV / xlsx 同口径）
                    if (!item.IsJudged)
                    {
                        return ("NG", ngColor, null);
                    }

                    return (item.IsOk ? "OK" : "NG", item.IsOk ? okColor : ngColor, null);

                default:
                    return ("-", normal, null);
            }
        }

        private static (string Text, Color ForeColor, Color? BackColor) FormatNumeric(
            double? value, TestItemResult item, Color normal, Color okColor, Color ngColor)
        {
            if (value is null)
            {
                return ("-", normal, null);
            }

            // 老程序 RefreshCalculate：只要该测试项参与判定（非 IsIgnore），扭矩/角度格就是 OK 绿 / NG 红；
            // 未判定项按老结构「无 N/A」口径落 NG 红，避免同一行一格红一格黑
            Color color = item.IsJudged ? (item.IsOk ? okColor : ngColor) : ngColor;
            // F3 天然补零，与老程序「三位小数」一致；Invariant 与 CSV 写入器同口径
            return (value.Value.ToString("F3", CultureInfo.InvariantCulture), color, null);
        }

        /// <summary>表格单元格：UILabel（宋体 15、居中、深灰），边框由整幅图落定后统一补画</summary>
        private static UILabel CreateTableCell(
            TablePaint paint, string name, Rectangle bounds, string text, Color? foreColor = null, Color? backColor = null)
        {
            return new UILabel
            {
                Name = name,
                AutoSize = false,
                Bounds = bounds,
                Text = text,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = FitCellFont(paint, text, bounds.Width, bounds.Height),
                ForeColor = foreColor ?? ParseColor(StationPanelTables.ForeColorHex, Color.Black),
                // 不写透明度：老程序的单元格没设 BackColor，等价于继承 Panel 背色，
                // 而透明背景在离屏 DrawToBitmap 里很容易变成黑底
                BackColor = Opaque(backColor ?? paint.CellBackColor, paint.CellBackColor)
            };
        }

        /// <summary>
        /// 老程序 <c>RedrawingPanelUtils.changeLabelFont</c>：文字放不下时按 0.25 递减字号，
        /// 直到「一行字数 × 行数」装得下。长序列号/长测试项名列靠这个才不至于被截成省略号。
        /// <para>
        /// 字体走 <see cref="FontCache"/>：以前每个单元格都 <c>new FontFamily</c> + <c>new Font</c>
        /// 且从不释放，批量导出时 GDI 句柄持续增长、越跑越慢。
        /// </para>
        /// </summary>
        private static Font FitCellFont(TablePaint paint, string text, int width, int height)
        {
            float size = StationPanelTables.FontSize;
            if (string.IsNullOrEmpty(text) || width <= 0 || height <= 0)
            {
                return paint.Fonts.Get(StationPanelTables.FontFamily, size, FontStyle.Regular);
            }

            while (size > 6f)
            {
                SizeF unit = paint.Measure.MeasureString("0", paint.Fonts.Get(StationPanelTables.FontFamily, size, FontStyle.Regular));
                if (unit.Width <= 0 || unit.Height <= 0)
                {
                    break;
                }

                int oneRowFontNum = (int)((double)width / unit.Width) + 3;
                int colNum = (int)((double)height / unit.Height);
                int needColNum = (int)Math.Ceiling((double)text.Length / oneRowFontNum);
                if (colNum > needColNum)
                {
                    break;
                }

                size -= 0.25f;
            }

            return paint.Fonts.Get(StationPanelTables.FontFamily, size, FontStyle.Regular);
        }

        /// <summary>表格绘制上下文：一次渲染共用一把测量 Graphics + 单元格背色 + 字体缓存</summary>
        private sealed record TablePaint(Graphics Measure, Color CellBackColor, FontCache Fonts);

        /// <summary>补画表格单元格边框（FixedSingle 口径：1px WindowFrame）</summary>
        private static void DrawTableBorders(Bitmap canvas, List<Rectangle> cells)
        {
            if (cells.Count == 0)
            {
                return;
            }

            using Graphics graphics = Graphics.FromImage(canvas);
            foreach (Rectangle cell in cells)
            {
                ControlPaint.DrawBorder(graphics, cell, TableBorderColor, ButtonBorderStyle.Solid);
            }
        }

        /// <summary>Kind=SourceBackdrop：把源图指定矩形搬到画布（默认关闭的降级手段，不用于二维码）</summary>
        private static Control BuildSourceBackdrop(
            StationPanelElement element, Rectangle bounds, string? sourceBackdropPath, IList<string>? warnings)
        {
            PictureBox box = new()
            {
                Name = element.Name,
                Bounds = bounds,
                SizeMode = PictureBoxSizeMode.Normal,
                BackColor = ParseColor(element.BackColorHex, Color.White)
            };

            if (string.IsNullOrWhiteSpace(sourceBackdropPath) || !File.Exists(sourceBackdropPath))
            {
                return box;
            }

            try
            {
                using FileStream stream = new(sourceBackdropPath, FileMode.Open, FileAccess.Read);
                using Image source = Image.FromStream(stream);
                Bitmap cropped = new(bounds.Width, bounds.Height);
                using (Graphics graphics = Graphics.FromImage(cropped))
                {
                    graphics.DrawImage(
                        source,
                        new Rectangle(0, 0, bounds.Width, bounds.Height),
                        new Rectangle(element.SourceBackdropX ?? element.X, element.SourceBackdropY ?? element.Y, bounds.Width, bounds.Height),
                        GraphicsUnit.Pixel);
                }

                box.Image = cropped;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException)
            {
                warnings?.Add(string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchWarnPanelBackdropFormat"],
                    ex.Message));
            }

            return box;
        }

        private static Font BuildFont(StationPanelElement element, StationPanelTemplate template, FontCache fonts)
        {
            string family = element.FontFamily
                ?? template.FontFamily
                ?? StationPanelTemplateParser.DefaultFontFamily;
            float size = element.FontSize ?? 9f;
            FontStyle style = element.Bold == true ? FontStyle.Bold : FontStyle.Regular;
            return fonts.Get(family, size, style);
        }

        /// <summary>
        /// 单次渲染的字体缓存：同一 (字体族, 字号, 样式) 只建一份 <see cref="Font"/>，
        /// 渲染结束统一 <see cref="Dispose"/>。
        /// <para>
        /// 以前每个标签/每个单元格都 new 一个 Font/FontFamily 且从不释放，
        /// 批量导出几百条后面板合成会越来越慢（GDI 句柄涨到上限后才回收）。
        /// </para>
        /// </summary>
        private sealed class FontCache : IDisposable
        {
            private readonly Dictionary<(string Family, float Size, FontStyle Style), Font> _fonts = [];

            public Font Get(string family, float size, FontStyle style)
            {
                (string Family, float Size, FontStyle Style) key = (family, size, style);
                if (_fonts.TryGetValue(key, out Font? cached))
                {
                    return cached;
                }

                Font font = new(family, size, style, GraphicsUnit.Point);
                _fonts[key] = font;
                return font;
            }

            public void Dispose()
            {
                foreach (Font font in _fonts.Values)
                {
                    font.Dispose();
                }

                _fonts.Clear();
            }
        }

        /// <summary>递归 CreateControl：未挂窗体的控件不建句柄就不会绘制（SunnyUI 控件尤其需要）</summary>
        private static void CreateHandles(Control control)
        {
            control.CreateControl();
            foreach (Control child in control.Controls)
            {
                CreateHandles(child);
            }
        }

        private static ContentAlignment ParseTextAlign(string? textAlign)
        {
            return Enum.TryParse(textAlign, ignoreCase: true, out ContentAlignment alignment)
                ? alignment
                : ContentAlignment.MiddleLeft;
        }

        private static HorizontalAlignment ParseHorizontalAlignment(string? textAlign)
        {
            if (Enum.TryParse(textAlign, ignoreCase: true, out ContentAlignment alignment))
            {
                return alignment switch
                {
                    ContentAlignment.TopLeft or ContentAlignment.MiddleLeft or ContentAlignment.BottomLeft => HorizontalAlignment.Left,
                    ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter => HorizontalAlignment.Center,
                    _ => HorizontalAlignment.Right
                };
            }

            return HorizontalAlignment.Left;
        }

        private static BorderStyle ParseBorderStyle(string? borderStyle)
        {
            return Enum.TryParse(borderStyle, ignoreCase: true, out BorderStyle style) ? style : BorderStyle.None;
        }

        /// <summary>解析 "#RRGGBB"（解析失败回退给定颜色；"Transparent" 视为透明）</summary>
        private static Color ParseColor(string? hex, Color fallback)
        {
            if (string.Equals(hex?.Trim(), "Transparent", StringComparison.OrdinalIgnoreCase))
            {
                return Color.Transparent;
            }

            return ZedGraphCaseChartRenderer.ParseColor(hex, fallback);
        }

        /// <summary>
        /// 专用 STA 线程（懒启动、常驻）：<c>DrawToBitmap</c> 与 comctl32 主题需要 STA。
        /// <para>
        /// 以前每次渲染都新建一个 STA 线程再 <c>Join</c>：批量导出几百条就是几百次线程创建/销毁，
        /// 而且每个新线程都要重新走一遍视觉样式初始化。改为一条常驻 STA 线程 + 任务队列，
        /// 与 <c>CurrentRecordPanelCompositor</c> 的专用 Dispatcher 同思路。
        /// </para>
        /// </summary>
        private static readonly Lazy<StaDispatcher> Dispatcher =
            new(() => new StaDispatcher(), LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>
        /// 在常驻 STA 线程上执行（同步等待结果，异常原样带回调用线程）。
        /// </summary>
        private static T RunSta<T>(Func<T> action)
        {
            T result = default!;
            Exception? error = null;
            using ManualResetEventSlim finished = new(initialState: false);

            Dispatcher.Value.Invoke(() =>
            {
                try
                {
                    // 老程序是不感知 DPI 的 WinForms：本线程按 96dpi 口径布局与绘制（见 LegacyDpiContext）。
                    // 不切上下文，SunnyUI 会按系统 DPI（150%/200%）放大字号与内边距，
                    // 而模板里的控件矩形是 96dpi 设计像素 → 文字溢出控件、控件相互遮挡。
                    // DPI 上下文是线程级作用域，所以每次任务都要重新进入（线程现在是复用的）。
                    using IDisposable? dpiScope = LegacyDpiContext.EnterUnaware();
                    EnsureVisualStyles();
                    result = action();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    finished.Set();
                }
            });

            finished.Wait();

            if (error is not null)
            {
                // 取消必须「原样」抛出：编排器（CaseBatchExporter）靠 OperationCanceledException 区分
                // 「用户取消」与「图像后端故障」。若一并包成 InvalidOperationException，取消会被
                // 误判成失败并写进逐条明细，用户看到的是「导出失败」而不是「已取消」。
                if (error is OperationCanceledException)
                {
                    ExceptionDispatchInfo.Capture(error).Throw();
                }

                throw new InvalidOperationException($"工位面板离屏合成失败：{error.Message}", error);
            }

            return result;
        }

        /// <summary>常驻 STA 线程 + 串行任务队列（一条线程跑完所有渲染任务）</summary>
        private sealed class StaDispatcher
        {
            private readonly BlockingCollection<Action> _queue = new();

            public StaDispatcher()
            {
                Thread thread = new(Pump)
                {
                    IsBackground = true,
                    Name = "CasePanelCompositor"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }

            /// <summary>投递任务（不等待完成；调用方自己用事件同步）</summary>
            public void Invoke(Action action)
            {
                _queue.Add(action);
            }

            private void Pump()
            {
                foreach (Action action in _queue.GetConsumingEnumerable())
                {
                    // 单个任务的异常已在任务内部捕获并回传，这里不能再抛：抛出去线程就死了
                    action();
                }
            }
        }

        /// <summary>
        /// 视觉样式只需进程内启用一次：不调 <c>EnableVisualStyles</c> 会得到 flat 控件（与老程序不一致）。
        /// </summary>
        private static void EnsureVisualStyles()
        {
            if (Interlocked.Exchange(ref _visualStylesApplied, 1) != 0)
            {
                return;
            }

            try
            {
                WinFormsApplication.EnableVisualStyles();
                WinFormsApplication.SetCompatibleTextRenderingDefault(false);
            }
            catch (InvalidOperationException)
            {
                // 已有控件创建时再设置会抛异常：此时视觉样式状态已确定，忽略即可
            }
        }
    }
}
