using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppFramework.Core.Collections;
using Application = System.Windows.Application;
// 别名钉死 WPF 版本：Image/Brush/Brushes/Color/Grid/FontFamily/HorizontalAlignment/Application
// 在 System.Drawing、System.Windows.Forms 里都有同名物（启用 WinForms 隐式 using 的工程会撞 CS0104 二义性），
// 而别名指令优先于命名空间导入，写上后这个文件在任何工程里都不会歧义。
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Grid = System.Windows.Controls.Grid;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;

namespace AppFramework.Core.Rendering;

/// <summary>
/// 轻量 Markdown → <see cref="FlowDocument"/> 渲染器（ST-14 文档页内嵌查看用）。
/// <para>
/// 项目文档约定以 Markdown 书写（便于修改编辑、也便于配图），而客户端编译图里没有 WebView/HTML 渲染器，
/// 也不为这一个页面新增 NuGet 依赖，故自持一个够用子集的行式解析器：
/// 标题 h1-h6、无序/有序列表（按缩进嵌套）、围栏代码块、引用、分隔线、管道表格、
/// 行内 <c>**粗体**</c> / <c>*斜体*</c> / <c>`行内代码`</c> / <c>[文字](链接)</c> / <c>![说明](图片)</c>。
/// 未识别的语法按普通文本呈现——宁可少排版，也不把文档渲染成空白或抛异常。
/// </para>
/// 富格式（PDF/HTML 等）不在本渲染器职责内：由调用方交系统默认程序打开。
/// </summary>
public static class MarkdownFlowRenderer
{
    /// <summary>单个文档内嵌渲染的字符上限（超出截断并提示，防超大文本把 UI 线程压死）。</summary>
    public const int MaxRenderChars = 1_500_000;

    /// <summary>渲染入口：内部换成实例（携带本次渲染上下文），外部保持静态调用习惯。</summary>
    public static FlowDocument Render(string text, bool markdown, MarkdownRenderContext? context = null) =>
        new Impl(context).Render(text, markdown);

    /// <summary>
    /// 图片字节解析器：把 <c>![alt](src)</c> 里的 <paramref name="src"/> 换成本地可读字节。
    /// 返回 null 表示取不到（渲染成占位说明而不是空白）。
    /// </summary>
    public delegate Task<byte[]?> MarkdownImageResolver(string src, CancellationToken cancellationToken);

    /// <summary>
    /// 渲染上下文：<paramref name="BaseDirectory"/> 用来解析相对图片路径（文档所在目录），
    /// <paramref name="ImageResolver"/> 用来取图（本地/内联 data URI/远程由实现方决定）。
    /// 两者都不给时，图片语法退化为“[图片：alt (src)]”文字提示。
    /// </summary>
    public sealed record MarkdownRenderContext(
        string? BaseDirectory = null,
        MarkdownImageResolver? ImageResolver = null);

    /// <summary>
    /// 行式解析实现。按 Markdown 常见块级语法分派，块与行内语法共用 <see cref="Inlines"/>。
    /// </summary>
    private sealed class Impl
    {
        private static readonly Regex HeadingRx = new(@"^(?<level>#{1,6})\s+(?<text>.*?)\s*#*\s*$", RegexOptions.Compiled);
        private static readonly Regex HorizontalRuleRx = new(@"^\s*(?:-{3,}|\*{3,}|_{3,})\s*$", RegexOptions.Compiled);
        private static readonly Regex FenceRx = new(@"^\s*```", RegexOptions.Compiled);
        private static readonly Regex QuoteRx = new(@"^\s*>\s?(?<text>.*)$", RegexOptions.Compiled);
        private static readonly Regex UltraRx = new(@"^\s*(?<indent> *)[-*+]\s+(?<text>.*)$", RegexOptions.Compiled);
        private static readonly Regex OrderRx = new(@"^\s*(?<indent> *)\d+[.)]\s+(?<text>.*)$", RegexOptions.Compiled);
        private static readonly Regex TableSeparatorRx = new(@"^\s*\|?[\s:|-]*-[\s:|-]*\|?\s*$", RegexOptions.Compiled);

        /// <summary>行内语法：图片必须先于链接（<c>![</c> 与 <c>[</c> 只差一个叹号）。</summary>
        private static readonly Regex InlineRx = new(
            @"(?<code>`[^`]+`)"
            + @"|(?<img>!\[(?<imgAlt>[^\]]*)\]\((?<imgSrc>[^)]*)\))"
            + @"|(?<bold>\*\*[^*]+\*\*|__[^\n_]+__)"
            + @"|(?<link>\[(?<linkText>[^\]]*)\]\((?<linkUrl>[^)]*)\))"
            + @"|(?<italic>\*(?!\s)[^*\n]+\*|(?<!\w)_(?!\s)[^_\n]+_(?!\w))",
            RegexOptions.Compiled);

        private readonly MarkdownRenderContext _context;
        private readonly List<(int Indent, List Ls)> _listStack = [];

        public Impl(MarkdownRenderContext? context) => _context = context ?? new MarkdownRenderContext();

        public FlowDocument Render(string text, bool markdown)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(18, 14, 18, 14),
                FontFamily = new FontFamily("Microsoft YaHei, Segoe UI"),
                FontSize = 15,
                // FlowDocument 没有 TextWrapping（那是 TextBlock/Paragraph 上的）：
                // 段落内文字默认随页面宽度换行，只在标题等少数场合单独设换行
            };

            if (string.IsNullOrEmpty(text))
            {
                doc.Blocks.Add(Paragraph(Run("—"), opacity: 0.6));
                return doc;
            }

            bool truncated = text.Length > MaxRenderChars;
            string body = truncated ? text[..MaxRenderChars] : text;

            if (markdown)
            {
                RenderMarkdown(doc, body);
            }
            else
            {
                RenderPlain(doc, body);
            }

            if (truncated)
            {
                doc.Blocks.Add(Paragraph(Run($"……（内容过长，仅渲染前 {MaxRenderChars:N0} 字符，完整文档请用系统程序打开）"), opacity: 0.75));
            }
            return doc;
        }

        // ===== 纯文本 =====

        private static void RenderPlain(FlowDocument doc, string body)
        {
            var mono = new FontFamily("Consolas, Microsoft YaHei Mono, Courier New");
            foreach (string line in SplitLines(body))
            {
                doc.Blocks.Add(new Paragraph(Run(line))
                {
                    FontFamily = mono,
                    FontSize = 13.5,
                    Margin = new Thickness(0),
                });
            }
        }

        // ===== Markdown 块级 =====

        private void RenderMarkdown(FlowDocument doc, string body)
        {
            string[] lines = SplitLines(body);
            _listStack.Clear();

            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i];

                // 围栏代码块：整段原样（保留换行与缩进），直到下一个 ``` 或文档结束
                if (FenceRx.IsMatch(line))
                {
                    CloseLists(doc);
                    var code = new StringBuilder();
                    i++;
                    while (i < lines.Length && !FenceRx.IsMatch(lines[i]))
                    {
                        code.AppendLine(lines[i]);
                        i++;
                    }
                    i++; // 跳过收尾 ```（已越界时无害）
                    doc.Blocks.Add(CodeBlock(code.ToString().TrimEnd()));
                    continue;
                }

                // 表格：本行含 |，下一行是分隔行
                if (IsTableRow(line) && i + 1 < lines.Length && TableSeparatorRx.IsMatch(lines[i + 1]) && lines[i + 1].Contains('-'))
                {
                    CloseLists(doc);
                    i = AppendTable(doc, lines, i);
                    continue;
                }

                Match heading = HeadingRx.Match(line);
                if (heading.Success)
                {
                    CloseLists(doc);
                    doc.Blocks.Add(Heading(heading.Groups["text"].Value, heading.Groups["level"].Value.Length));
                    i++;
                    continue;
                }

                // 图片独占一行（块级图片）：可以居中、可以限宽，比塞在段落里更像“插图”
                if (TryMatchWholeLineImage(line, out string alt, out string src))
                {
                    CloseLists(doc);
                    doc.Blocks.Add(Figure(alt, src));
                    i++;
                    continue;
                }

                if (HorizontalRuleRx.IsMatch(line))
                {
                    CloseLists(doc);
                    doc.Blocks.Add(HorizontalRule());
                    i++;
                    continue;
                }

                Match quote = QuoteRx.Match(line);
                if (quote.Success)
                {
                    CloseLists(doc);
                    var quoted = new StringBuilder(quote.Groups["text"].Value);
                    i++;
                    while (i < lines.Length && QuoteRx.IsMatch(lines[i]))
                    {
                        quoted.Append('\n').Append(QuoteRx.Match(lines[i]).Groups["text"].Value);
                        i++;
                    }
                    doc.Blocks.Add(Quote(quoted.ToString()));
                    continue;
                }

                Match ultra = UltraRx.Match(line);
                Match order = ultra.Success ? Match.Empty : OrderRx.Match(line);
                if (ultra.Success || order.Success)
                {
                    Match m = ultra.Success ? ultra : order;
                    AppendListItem(doc, m.Groups["indent"].Value.Length, order.Success, m.Groups["text"].Value);
                    i++;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    CloseLists(doc);
                    i++;
                    continue;
                }

                // 普通段落：连续非空且不属其它块级语法的行并入同一段（Markdown 软换行语义）
                CloseLists(doc);
                var para = new StringBuilder(line);
                i++;
                while (i < lines.Length && IsParagraphContinuation(lines, i))
                {
                    para.Append('\n').Append(lines[i]);
                    i++;
                }
                doc.Blocks.Add(Paragraph(Inlines(para.ToString()), opacity: 1));
            }

            CloseLists(doc);
        }

        private static bool IsParagraphContinuation(string[] lines, int i)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)
                || HeadingRx.IsMatch(line)
                || FenceRx.IsMatch(line)
                || QuoteRx.IsMatch(line)
                || UltraRx.IsMatch(line)
                || OrderRx.IsMatch(line)
                || HorizontalRuleRx.IsMatch(line))
            {
                return false;
            }
            // 表格起始行（下一行是分隔行）要断段
            return !(IsTableRow(line) && i + 1 < lines.Length && TableSeparatorRx.IsMatch(lines[i + 1]));
        }

        /// <summary>列表项入树：缩进更深就在上一条项里嵌新列表，回退就出栈到目标层。</summary>
        private void AppendListItem(FlowDocument doc, int indent, bool ordered, string text)
        {
            int level = indent / 2;

            if (_listStack.Count == 0 || level > _listStack[^1].Indent)
            {
                var ls = NewList(ordered);
                if (_listStack.Count == 0)
                {
                    doc.Blocks.Add(ls);
                }
                else if (_listStack[^1].Ls.ListItems.Count > 0)
                {
                    // ListItemCollection 没有索引器，只能枚举取末项
                    ListItem? last = _listStack[^1].Ls.ListItems.OfType<ListItem>().LastOrDefault();
                    if (last is not null)
                    {
                        last.Blocks.Add(ls);
                    }
                }
                else
                {
                    doc.Blocks.Add(ls);
                }
                _listStack.Add((level, ls));
            }
            else
            {
                while (_listStack.Count > 1 && _listStack[^1].Indent > level)
                {
                    _listStack.RemoveAt(_listStack.Count - 1);
                }

                // WPF 列表用 MarkerStyle（TextMarkerStyle），没有 HTML 意义上的 ListStyle
                if ((_listStack[^1].Ls.MarkerStyle == TextMarkerStyle.Decimal) != ordered)
                {
                    // 同层换序（`-` 紧跟 `1.`）：另起一个同层列表，别把有序号丢了
                    var swapped = NewList(ordered);
                    doc.Blocks.Add(swapped);
                    _listStack[^1] = (level, swapped);
                }
            }

            List host = _listStack[^1].Ls;
            host.ListItems.Add(new ListItem(Paragraph(Inlines(text), opacity: 1))
            {
                Margin = new Thickness(0, 1, 0, 1),
            });
        }

        private static List NewList(bool ordered) => new()
        {
            MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(18, 2, 0, 6),
            Padding = new Thickness(0),
        };

        /// <summary>
        /// 非列表行到来：清掉在途列表栈，下一个列表另起一个 <see cref="List"/>。
        /// 列表项是边写边挂的（<see cref="_listStack"/> 里的 List 已在文档中），所以“清栈”只是清栈——
        /// 已挂上去的内容不会因此丢失。
        /// </summary>
        private void CloseLists(FlowDocument doc) => _listStack.Clear();

        /// <summary>管道表格：首行表头、第二行分隔行（跳过）、其余数据行；返回消费到的下一行下标。</summary>
        private int AppendTable(FlowDocument doc, string[] lines, int start)
        {
            string[] header = SplitCells(lines[start]);
            var rows = new List<string[]> { header };
            int i = start + 2;
            while (i < lines.Length && IsTableRow(lines[i]))
            {
                rows.Add(SplitCells(lines[i]));
                i++;
            }

            int columnCount = header.Length;
            Brush? lineBrush = FindBrush("BorderBrush", Brushes.Gray);
            var table = new Table
            {
                CellSpacing = 0,
                BorderBrush = lineBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 6, 0, 10),
            };
            for (int c = 0; c < columnCount; c++)
            {
                table.Columns.Add(new TableColumn());
            }

            var group = new TableRowGroup();
            table.RowGroups.Add(group);

            for (int r = 0; r < rows.Count; r++)
            {
                var row = new TableRow();
                string[] cells = rows[r];
                for (int c = 0; c < columnCount; c++)
                {
                    string cell = c < cells.Length ? cells[c] : string.Empty;
                    Paragraph cellParagraph = Paragraph(Inlines(cell), opacity: 1);
                    cellParagraph.Margin = new Thickness(0);
                    var tc = new TableCell(cellParagraph)
                    {
                        BorderBrush = lineBrush,
                        BorderThickness = new Thickness(0, 0, 1, 1),
                        Background = r == 0 ? FindBrush("RegionBrush", null) : null,
                        Padding = new Thickness(7, 4, 7, 4),
                        FontWeight = r == 0 ? FontWeights.Bold : FontWeights.Normal,
                    };
                    row.Cells.Add(tc);
                }
                group.Rows.Add(row);
            }

            doc.Blocks.Add(table);
            return i;
        }

        private static bool IsTableRow(string line) =>
            line.Contains('|') && !FenceRx.IsMatch(line) && !HeadingRx.IsMatch(line);

        private static string[] SplitCells(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith('|'))
            {
                trimmed = trimmed[1..];
            }
            if (trimmed.EndsWith('|'))
            {
                trimmed = trimmed[..^1];
            }
            return trimmed.Split('|').Select(static s => s.Trim()).ToArray();
        }

        // ===== 行内语法 =====

        private IEnumerable<Inline> Inlines(string text)
        {
            var result = new List<Inline>();
            if (string.IsNullOrEmpty(text))
            {
                result.Add(Run(string.Empty));
                return result;
            }

            int last = 0;
            foreach (Match m in InlineRx.Matches(text))
            {
                if (m.Index > last)
                {
                    result.Add(Run(text[last..m.Index]));
                }

                if (m.Groups["code"].Success)
                {
                    result.Add(CodeInline(m.Groups["code"].Value.Trim('`')));
                }
                else if (m.Groups["img"].Success)
                {
                    result.Add(ImageInline(m.Groups["imgAlt"].Value, m.Groups["imgSrc"].Value));
                }
                else if (m.Groups["bold"].Success)
                {
                    result.Add(new Bold(Run(m.Groups["bold"].Value[2..^2])));
                }
                else if (m.Groups["link"].Success)
                {
                    string url = m.Groups["linkUrl"].Value.Trim();
                    string label = m.Groups["linkText"].Value;
                    // 文档内链接只给“可点=可看地址”的语义：点击交系统默认浏览器，不在应用内开网络视图
                    var link = new Hyperlink(Run(label.Length > 0 ? label : url)) { ToolTip = url };
                    link.Click += (_, _) => TryOpenExternal(url);
                    result.Add(link);
                }
                else if (m.Groups["italic"].Success)
                {
                    string raw = m.Groups["italic"].Value.Trim('*', '_');
                    result.Add(new Italic(Run(raw)));
                }

                last = m.Index + m.Length;
            }

            if (last < text.Length)
            {
                result.Add(Run(text[last..]));
            }
            if (result.Count == 0)
            {
                result.Add(Run(text));
            }
            return result;
        }

        private static bool TryMatchWholeLineImage(string line, out string alt, out string src)
        {
            Match m = InlineRx.Match(line.Trim());
            alt = string.Empty;
            src = string.Empty;
            if (!m.Success || !m.Groups["img"].Success || m.Index != 0)
            {
                return false;
            }
            // 整行就是一张图（后面只允许尾随空格或标题注释）
            string rest = line.Trim()[m.Length..].Trim();
            if (rest.Length > 0)
            {
                return false;
            }
            alt = m.Groups["imgAlt"].Value;
            src = m.Groups["imgSrc"].Value.Trim();
            return true;
        }

        // ===== 块构造 =====

        /// <summary>
        /// Block/Inline 不是 UIElement，没有 <c>Opacity</c> 可设——想要“浅一点”只能压前景色 alpha。
        /// 前景色多为继承而来（可能已冻结、或是主题动态画刷），不能原地改，取色重做一个冻结画刷。
        /// </summary>
        private static void ApplyFade(TextElement element, double opacity)
        {
            if (opacity is <= 0 or >= 1)
            {
                return;
            }
            Color color = (element.Foreground as SolidColorBrush)?.Color ?? Colors.Black;
            var faded = new SolidColorBrush(Color.FromArgb((byte)(color.A * opacity), color.R, color.G, color.B));
            faded.Freeze();
            element.Foreground = faded;
        }

        private static Paragraph Paragraph(Inline inline, double opacity)
        {
            var p = new Paragraph(inline) { Margin = new Thickness(0, 2, 0, 6) };
            ApplyFade(p, opacity);
            return p;
        }

        private Paragraph Paragraph(IEnumerable<Inline> inlines, double opacity)
        {
            var p = new Paragraph { Margin = new Thickness(0, 2, 0, 6) };
            foreach (Inline inline in inlines)
            {
                p.Inlines.Add(inline);
            }
            ApplyFade(p, opacity);
            return p;
        }

        private Paragraph Heading(string text, int level)
        {
            var p = new Paragraph
            {
                FontWeight = FontWeights.Bold,
                FontSize = level switch
                {
                    1 => 24,
                    2 => 20,
                    3 => 17.5,
                    4 => 16,
                    _ => 15,
                },
                Margin = new Thickness(0, level <= 2 ? 14 : 10, 0, 6),
            };
            foreach (Inline inline in Inlines(text))
            {
                p.Inlines.Add(inline);
            }
            Brush? primary = level <= 2 ? FindBrush("PrimaryBrush", null) : null;
            if (primary is not null)
            {
                p.Foreground = primary;
            }
            return p;
        }

        /// <summary>块级插图：居中、限宽高、可点开放大（交系统默认图片查看器），下方带说明文字。</summary>
        private Block Figure(string alt, string src)
        {
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(BuildImage(alt, src, maxHeight: 520, maxWidth: 900, center: true));
            panel.Children.Add(new TextBlock
            {
                Text = alt,
                FontSize = 12.5,
                Opacity = 0.65,
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Visibility = string.IsNullOrWhiteSpace(alt) ? Visibility.Collapsed : Visibility.Visible,
            });

            return new BlockUIContainer(panel) { Margin = new Thickness(0, 8, 0, 12) };
        }

        private Inline ImageInline(string alt, string src)
        {
            var container = new InlineUIContainer(BuildImage(alt, src.Trim(), maxHeight: 420, maxWidth: 620, center: false))
            {
                BaselineAlignment = BaselineAlignment.Center,
            };
            if (!string.IsNullOrWhiteSpace(alt))
            {
                container.ToolTip = alt;
            }
            return container;
        }

        /// <summary>
        /// 图片宿主：<see cref="Image"/> 与“取不到图”的提示叠在同一格，取到就只显示图，取不到就只显示带虚线框说明——
        /// 空 <see cref="Image"/> 没有尺寸，用户既看不见也摸不着（ToolTip 都挂不上），所以一定要留一行可见文字。
        /// </summary>
        private FrameworkElement BuildImage(string alt, string src, double maxHeight, double maxWidth, bool center)
        {
            var holder = new Image
            {
                Stretch = Stretch.Uniform,
                MaxHeight = maxHeight,
                MaxWidth = maxWidth,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            // TextBlock 自身没有 BorderBrush/BorderThickness（那是 Block 层面的属性），
            // 所以占位提示要套一层 Border 才画得出框——不然读者只会看到一行光秃秃的字，不知道那里本该有图
            var placeholder = new Border
            {
                Padding = new Thickness(8, 4, 8, 4),
                BorderBrush = FindBrush("SplitBrush", null) ?? Brushes.Gray,
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    FontSize = 12.5,
                    Opacity = 0.7,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            if (center)
            {
                holder.HorizontalAlignment = HorizontalAlignment.Center;
                placeholder.HorizontalAlignment = HorizontalAlignment.Center;
            }

            var grid = new Grid();
            grid.Children.Add(holder);
            grid.Children.Add(placeholder);

            LoadInto(holder, placeholder, src, alt);
            holder.MouseLeftButtonUp += (_, _) => TryOpenExternal(ResolveForExternal(src));
            placeholder.MouseLeftButtonUp += (_, _) => TryOpenExternal(ResolveForExternal(src));
            return grid;
        }

        /// <summary>
        /// 取图并填进 <see cref="Image"/>：data URI 就地解码；本地相对路径按文档目录解析；
        /// 其余（http/https 等）交上下文提供的解析器。取不到时给一行可见提示，不留空白；
        /// 失败的**原因**（本地未找到 / 解码失败 / 未取到）写进 ToolTip，供文档作者定位写错的路径。
        /// </summary>
        private void LoadInto(Image target, Border placeholder, string src, string alt)
        {
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                Apply(target, placeholder, TryDecodeDataUri(src), src, alt, "内联图片（data URI）解码失败");
                return;
            }

            string? localPath = ResolveLocalPath(src);
            if (localPath is not null && File.Exists(localPath))
            {
                byte[]? bytes = ReadLocalImage(localPath);
                if (bytes is { Length: > 0 })
                {
                    Apply(target, placeholder, bytes, src, alt, $"图片解码失败：{localPath}");
                    return;
                }

                ShowMissing(target, placeholder, alt, src, $"图片读取失败：{localPath}");
                return;
            }

            string missReason = localPath is null
                ? "没有可解析的本地目录（渲染时未传 BaseDirectory）"
                : $"本地未找到：{localPath}";
            if (_context.ImageResolver is null)
            {
                // 没图也别白屏：把 alt/src 说出来，读者知道这里本该有张图
                ShowMissing(target, placeholder, alt, src, missReason);
                return;
            }

            ShowLoading(placeholder, alt);
            MarkdownImageResolver resolver = _context.ImageResolver;
            _ = Task.Run(async () =>
            {
                byte[]? bytes = null;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    bytes = await resolver(src, cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    bytes = null;
                }
                return bytes;
            }).ContinueWith(
                task => target.Dispatcher.BeginInvoke(new Action(() =>
                {
                    byte[]? bytes = task.IsFaulted ? null : task.Result;
                    Apply(target, placeholder, bytes, src, alt, $"{missReason}；在线取图也未成功");
                })),
                TaskScheduler.Default);
        }

        private static void Apply(Image target, Border placeholder, byte[]? bytes, string src, string alt, string missReason)
        {
            if (bytes is { Length: > 0 } && TryCreateBitmap(bytes, out BitmapImage? bitmap) && bitmap is not null)
            {
                target.Source = bitmap;
                target.Visibility = Visibility.Visible;
                placeholder.Visibility = Visibility.Collapsed;
                target.ToolTip = string.IsNullOrWhiteSpace(alt) ? src : alt;
                return;
            }
            ShowMissing(target, placeholder, alt, src, missReason);
        }

        /// <summary>占位框的说明文字（Border 套 TextBlock，取子元素赋值）。</summary>
        private static void SetPlaceholderText(Border placeholder, string text)
        {
            if (placeholder.Child is TextBlock textBlock)
            {
                textBlock.Text = text;
            }
        }

        private static void ShowLoading(Border placeholder, string alt)
        {
            SetPlaceholderText(placeholder, string.IsNullOrWhiteSpace(alt) ? "图片加载中…" : $"图片加载中：{alt}");
            placeholder.ToolTip = null;
            placeholder.Visibility = Visibility.Visible;
        }

        private static void ShowMissing(Image target, Border placeholder, string alt, string src, string reason)
        {
            target.Source = null;
            target.Visibility = Visibility.Collapsed;
            SetPlaceholderText(placeholder, string.IsNullOrWhiteSpace(alt) ? "[图片未能显示]" : $"[图片未能显示：{alt}]");
            placeholder.ToolTip = $"地址：{src}{Environment.NewLine}原因：{reason}";
            placeholder.Visibility = Visibility.Visible;
        }

        private string? ResolveLocalPath(string src)
        {
            if (_context.BaseDirectory is null || src.Length == 0)
            {
                return null;
            }
            try
            {
                // 去掉 query/anchor（本地路径偶尔被写成 img.png?v=1）
                int cut = src.IndexOfAny(['?', '#']);
                string name = cut > 0 ? src[..cut] : src;
                if (name.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    name = new Uri(name).LocalPath;
                }
                name = Uri.UnescapeDataString(name);
                string candidate = Path.IsPathRooted(name)
                    ? name
                    : Path.Combine(_context.BaseDirectory, name);
                return Path.GetFullPath(candidate);
            }
            catch
            {
                return null;
            }
        }

        private string ResolveForExternal(string src)
        {
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return src;
            }
            return ResolveLocalPath(src) ?? src;
        }

        private Paragraph CodeBlock(string code)
        {
            var p = new Paragraph
            {
                FontFamily = new FontFamily("Consolas, Microsoft YaHei Mono, Courier New"),
                FontSize = 13.5,
                Background = FindBrush("RegionBrush", null) ?? new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF7)),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 6, 0, 10),
                BorderBrush = FindBrush("SplitBrush", null) ?? Brushes.Transparent,
                BorderThickness = new Thickness(1),
            };
            // 代码块内不做行内语法解析，逐行保留缩进
            string[] rows = SplitLines(code);
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0)
                {
                    p.Inlines.Add(new LineBreak());
                }
                p.Inlines.Add(Run(rows[i]));
            }
            return p;
        }

        private static Inline CodeInline(string code) => new Run(code)
        {
            FontFamily = new FontFamily("Consolas, Microsoft YaHei Mono, Courier New"),
            Background = FindBrush("RegionBrush", null) ?? new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF7)),
        };

        private Paragraph Quote(string text)
        {
            var p = new Paragraph
            {
                Margin = new Thickness(10, 4, 0, 8),
                Padding = new Thickness(10, 4, 10, 4),
                BorderBrush = FindBrush("SplitBrush", null) ?? Brushes.Gray,
                BorderThickness = new Thickness(3, 0, 0, 0),
            };
            ApplyFade(p, 0.85);
            foreach (Inline inline in Inlines(text))
            {
                p.Inlines.Add(inline);
            }
            return p;
        }

        private static Block HorizontalRule() => new BlockUIContainer(new Separator
        {
            Margin = new Thickness(0, 10, 0, 10),
            Background = FindBrush("SplitBrush", null) ?? Brushes.LightGray,
        });

        // ===== 工具 =====

        private static Run Run(string text) => new(text);

        /// <summary>
        /// 图片字节缓存（阶段 2 B3）：容量有界避免 P0 隐患——无上限时长期运行会吃 GB 级内存。
        /// <para>预算依据：<c>docs/performance-optimization/direction-b-memory-efficiency.md</c> §B3：
        /// 项目文档图片总量 <c><200</c>，单张平均 <c><100KB</c>；取最宽位约 256 项 + 8MB 字节上限，
        /// 两条约束任一触发都近似 LRU 淘汰。</para>
        /// <para>仅缓存成功读取的非空字节（旧注释保留：“一次读失败若缓存→文件补上后永远占位”）。</para>
        /// </summary>
        private static readonly BoundedLruCache<string, byte[]> ImageCache = new(
            maxEntries: 256,
            maxTotalBytes: 8L * 1024 * 1024,
            sizeSelector: static bytes => bytes.Length,
            comparer: StringComparer.OrdinalIgnoreCase);

        /// <summary>读本地图片字节，只缓存成功结果：一次读失败若被缓存，之后文件补上了也永远显示占位。</summary>
        private static byte[]? ReadLocalImage(string path)
        {
            if (ImageCache.TryGetValue(path, out byte[] cached))
            {
                return cached;
            }

            byte[]? bytes = ReadFileSafe(path);
            if (bytes is { Length: > 0 })
            {
                ImageCache.Add(path, bytes);
            }
            return bytes;
        }

        private static byte[]? ReadFileSafe(string path)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch
            {
                return null;
            }
        }

        private static byte[]? TryDecodeDataUri(string src)
        {
            int comma = src.IndexOf(',');
            if (comma <= 0 || !src[..comma].Contains("base64", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            try
            {
                return Convert.FromBase64String(src[(comma + 1)..].Trim());
            }
            catch
            {
                return null;
            }
        }

        private static bool TryCreateBitmap(byte[] bytes, out BitmapImage? bitmap)
        {
            bitmap = null;
            try
            {
                using var ms = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad; // 读完即释放流，不留文件句柄
                // 不能写 BitmapCreateOptions.IgnoreImageCache：它走 WPF 的图像缓存分支，
                // 而该分支以 UriSource 为 key——用 StreamSource（UriSource 为 null）时 EndInit 直接抛
                // ArgumentNullException("key")，被下面吞成 false 后所有图（本地/内联/远程）恒定不显示。
                // 字节每次都是新读的，不需要绕缓存；用 OnLoad 已保证不落文件句柄。
                image.StreamSource = ms;
                image.EndInit();
                image.Freeze(); // 冻结后可跨线程复用、也省下变更通知
                bitmap = image;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Brush? FindBrush(string key, Brush? fallback)
        {
            try
            {
                return Application.Current?.TryFindResource(key) as Brush ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static string[] SplitLines(string text) =>
            text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

        private static void TryOpenExternal(string target)
        {
            if (string.IsNullOrWhiteSpace(target) || target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            bool web = Uri.IsWellFormedUriString(target, UriKind.Absolute)
                && (target.StartsWith("http", StringComparison.OrdinalIgnoreCase) || target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase));
            bool file = File.Exists(target);
            if (!web && !file)
            {
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch
            {
                // 打不开不影响文档阅读
            }
        }
    }
}
