using System.Drawing;
using System.Globalization;
using System.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.TorqueTest.Case;
using AppFramework.Rendering.Panels;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Rendering.Tests.Panels;

/// <summary>
/// 老结构整机面板合成器（真实 WinForms + SunnyUI 控件离屏 <c>DrawToBitmap</c>）的产物护栏。
///
/// 为什么值得测：批量导出跑在 <c>Task.Run</c>（MTA）里，而 <c>DrawToBitmap</c> 与 comctl32 主题
/// 都要求 STA —— 一旦「调用方线程模型」漏进实现，现场表现就是「导出的 图像存档 是空白/全黑」。
/// 这里钉住四件事：尺寸 = 老程序截图口径的单工位面板 631×928、背景色按模板填满、
/// 两张自绘表格与图表真的落在了模板声明的矩形里、连续两次调用都不抛
/// （证明内部自建 STA 线程可复用，不依赖首次调用的副作用）。
/// </summary>
public sealed class LegacyWinFormsPanelCompositorTests
{
    private static readonly Color PanelBackground = Color.FromArgb(0xFF, 0xFF, 0xFF);

    /// <summary>面板最左侧的空白带（所有控件都从 x=3 开始）——取背景色只靠它最稳</summary>
    private static readonly Point BlankPixel = new(1, 900);

    [Fact]
    public void Render_ProducesPngAtWholeStationPanelSize()
    {
        byte[] png = Render();

        Assert.NotEmpty(png);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4));

        using Bitmap bitmap = Decode(png);
        Assert.Equal(631, bitmap.Width);
        Assert.Equal(928, bitmap.Height);
    }

    [Fact]
    public void Render_FillsTemplateBackColor()
    {
        using Bitmap bitmap = Decode(Render());

        Color pixel = bitmap.GetPixel(BlankPixel.X, BlankPixel.Y);
        Assert.Equal(PanelBackground.ToArgb(), pixel.ToArgb());
    }

    [Fact]
    public void Render_IsRepeatableOnItsOwnStaThread()
    {
        // 连续两次：若 STA 线程/视觉样式只对第一次生效，第二次就会抛或画空白
        byte[] first = Render();
        byte[] second = Render();

        using Bitmap firstBitmap = Decode(first);
        using Bitmap secondBitmap = Decode(second);
        Assert.Equal(firstBitmap.Size, secondBitmap.Size);
        Assert.Equal(
            firstBitmap.GetPixel(BlankPixel.X, BlankPixel.Y).ToArgb(),
            secondBitmap.GetPixel(BlankPixel.X, BlankPixel.Y).ToArgb());
    }

    [Fact]
    public void Render_LeavesSerialNumberBoxEmpty()
    {
        // 下方的手动输入/扫码框（tb_setsncode_1 = (132,34) 423×33）在老程序里是空的：
        // 该控件 ShowText=false，截图不该把序列号印进去（序列号只出现在 panel_detail 的列里）。
        // 取内部区域避开圆角边框。
        using Bitmap bitmap = Decode(Render());

        Assert.True(CountNonBackgroundPixels(bitmap, new Rectangle(140, 40, 400, 25)) < 20,
            "SN 输入框里出现了内容：该框在老程序里是空的（ShowText=false）");
    }

    [Fact]
    public void Render_DrawsBothSelfDrawnTables()
    {
        // 老程序两张表的表头行 y=0：panel_detail(3,72) 与 panel_archive(3,526)。
        // 表头 + 数据行都得有像素，否则就是「只画了空 Panel」。
        using Bitmap bitmap = Decode(Render());

        Assert.True(CountNonBackgroundPixels(bitmap, new Rectangle(3, 72, 413, 62)) > 200,
            "档案细节表（产品序列号 + 序号）没画出来");
        Assert.True(CountNonBackgroundPixels(bitmap, new Rectangle(3, 526, 624, 80)) > 300,
            "测试项结果表（表头 + 第一行）没画出来");
    }

    [Fact]
    public void Render_PastesSelectSuccessCheckIntoQrCodeBox()
    {
        // 老程序 RefreshQRCode：选中工位在 pbx_qrcode_show_1(562,2,65,65) 贴
        // Properties.Resources.image_select_success（绿色√，StretchImage）。
        // 原图 1328×1328、√ 只占中间一半，所以只断言「该格里有绿色像素」，不断言具体位置。
        using Bitmap bitmap = Decode(Render());

        Assert.True(CountGreenPixels(bitmap, new Rectangle(562, 2, 65, 65)) > 20,
            "右上角工位码格没有绿色√：图片资源没内嵌或没贴上");
    }

    [Fact]
    public void Render_SurvivesParallelCallsSharingTheEmbeddedImage()
    {
        // 批量导出是并发的。曾经因为多个 STA 线程同时画共享的内嵌图（绿色√），
        // GDI+ 抛「Object is currently in use elsewhere」弹窗——这里并发渲染钉住它。
        byte[][] results = new byte[6][];
        System.Threading.Tasks.Parallel.For(
            0, results.Length, index => results[index] = Render());

        using Bitmap first = Decode(results[0]);
        Assert.True(CountGreenPixels(first, new Rectangle(562, 2, 65, 65)) > 20,
            "并发渲染下的右上角绿色√丢了");
        foreach (byte[] png in results.Skip(1))
        {
            using Bitmap bitmap = Decode(png);
            Assert.Equal(first.GetPixel(594, 34).ToArgb(), bitmap.GetPixel(594, 34).ToArgb());
        }
    }

    [Fact]
    public void Render_SurvivesParallelCallsSharingTheChartImage()
    {
        // 现场弹窗的另一条路径：图表曾经直接挂在 PictureBox.Image 上，画发生在 DrawToBitmap 内部
        // （Control.OnPrint → PictureBox.OnPaint → Graphics.DrawImage → Image.get_RawFormat），包不住锁。
        // 现在图表也走「落图后贴」，这里并发钉住它。
        byte[] chart = SolidChartPng(Color.Magenta);
        byte[][] results = new byte[6][];
        System.Threading.Tasks.Parallel.For(0, results.Length, index =>
        {
            List<string> warnings = [];
            results[index] = LegacyWinFormsPanelCompositor.Render(
                Template(), Values(), Payload(), chart, sourceBackdropPath: null, warnings, CancellationToken.None);
        });

        foreach (byte[] png in results)
        {
            using Bitmap bitmap = Decode(png);
            Assert.Equal(Color.Magenta.ToArgb(), bitmap.GetPixel(300, 300).ToArgb());
        }
    }

    [Fact]
    public void Render_PastesChartIntoItsTemplateRectangle()
    {
        // 图表位图必须贴在模板声明的 (3,135) 624×389 里：随便给一张纯色图，该区域应当被它填满
        byte[] chart = SolidChartPng(Color.Magenta);
        List<string> warnings = [];
        byte[] png = LegacyWinFormsPanelCompositor.Render(
            Template(), Values(), Payload(), chart, sourceBackdropPath: null, warnings, CancellationToken.None);

        Assert.Empty(warnings);
        using Bitmap bitmap = Decode(png);
        // 取图表内部一点（避开边框）与图表下方一点（不该被染色）
        Assert.Equal(Color.Magenta.ToArgb(), bitmap.GetPixel(300, 300).ToArgb());
        Assert.NotEqual(Color.Magenta.ToArgb(), bitmap.GetPixel(300, 526).ToArgb());
    }

    [Fact]
    public void Render_HonorsCancellation()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => LegacyWinFormsPanelCompositor.Render(
            Template(), Values(), Payload(), chartPng: null, sourceBackdropPath: null, warnings: null, cts.Token));
    }

    /// <summary>
    /// 测试项表两列口径（与汇总 CSV / 合成 xlsx 共用同一套取值）：
    /// 纯值项「扭矩」「角度」两列同填判定值；点类项「扭矩 = 标注点 Y、角度 = 标注点 X」。
    /// 钉住的是真实缺陷：早先角度列取 <c>XValue</c> —— 纯值项那格直接显示 “-”，
    /// 与老程序截图逐格对照时一眼就能看出不一致。
    /// </summary>
    [Fact]
    public void FormatArchiveCell_ValueItemFillsBothTorqueAndAngleColumns()
    {
        TestItemResult item = new()
        {
            ItemName = "H1.2-H1.1",
            IsJudged = true,
            IsOk = true,
            Value = 8.35,
            IsCalculatedItem = true,
        };

        Assert.Equal(Expected(8.35),
            LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_tor_", item, 0).Text);
        Assert.Equal(Expected(8.35),
            LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_deg_", item, 0).Text);
    }

    [Fact]
    public void FormatArchiveCell_PointItemTakesMarkerAxes()
    {
        // 只输出 X 的点类项：XValue = -94.7、YValue = null。
        // 扭矩列必须取标注点 Y，否则会变成空或被错填成角度值。
        TestItemResult item = new()
        {
            ItemName = "Z0",
            IsJudged = true,
            IsOk = true,
            Value = -94.7,
            Marker = new CurvePoint(-94.7, -155.621),
            OutputAxis = OutputAxis.X,
            // 隐藏项照样有值：IsHidden 只影响输出列表可见性，不影响取值
            IsHidden = true,
        };

        Assert.Equal(Expected(-155.621),
            LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_tor_", item, 0).Text);
        Assert.Equal(Expected(-94.7),
            LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_deg_", item, 0).Text);
    }

    /// <summary>
    /// 数值列统一三位小数并补零（<c>12.5 → 12.500</c>）：老程序表格就是三位小数，
    /// 早先用 “0.###” 会出现「12.5」，与老程序逐格对照时一眼就能看出。
    /// </summary>
    [Fact]
    public void FormatArchiveCell_NumbersUseThreeDecimals()
    {
        TestItemResult item = new()
        {
            ItemName = "H1.2-H1.1",
            IsJudged = true,
            IsOk = true,
            Value = 12.5,
        };

        Assert.Equal("12.500", LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_tor_", item, 0).Text);
        Assert.Equal("12.500", LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_deg_", item, 0).Text);

        item = new TestItemResult { ItemName = "H1.2-H1.1", IsJudged = true, IsOk = true, Value = 1234.5678 };
        Assert.Equal("1234.568", LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_tor_", item, 0).Text);

        // 无值（无 Value 也无标注点）仍落 “-”，不能变成 “0.000”
        item = new TestItemResult { ItemName = "空", IsJudged = true, IsOk = true };
        Assert.Equal("-", LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_tor_", item, 0).Text);
    }

    /// <summary>
    /// 老结构没有 N/A：未判定项的判断列与数值列都按 NG 出。
    /// 钉住的是真实偏差：新结构保留 N/A，而老程序截图里永远是 OK / NG 二选一。
    /// </summary>
    [Fact]
    public void FormatArchiveCell_UnjudgedItemFallsBackToNg()
    {
        TestItemResult item = new()
        {
            ItemName = "Z0",
            IsJudged = false,
            Value = 1.5,
        };

        (string text, Color foreColor, Color? backColor) =
            LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_ng_", item, 0);
        Assert.Equal("NG", text);
        Assert.Equal(Color.Red.ToArgb(), foreColor.ToArgb());
        Assert.Null(backColor);

        // 数值列同口径（否则同一行一面红一面黑）
        Assert.Equal(Color.Red.ToArgb(),
            LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_tor_", item, 0).ForeColor.ToArgb());

        // 判定过的项仍按 OK 绿
        item = new TestItemResult { ItemName = "Z0", IsJudged = true, IsOk = true, Value = 1.5 };
        (text, foreColor, _) = LegacyWinFormsPanelCompositor.FormatArchiveCell("archiveLabel_ng_", item, 0);
        Assert.Equal("OK", text);
        Assert.Equal(Color.Green.ToArgb(), foreColor.ToArgb());
    }

    /// <summary>
    /// 输入框/下拉框的边框必须四边完整，且内嵌内容（档案名）要真的画出来。
    ///
    /// 为什么值得测：整树一次 <c>DrawToBitmap</c> 复合时，SunnyUI 输入框内部的内嵌编辑框
    /// （<c>UIEdit</c>）会沿父控件下边框盖掉一截（实测恰好 200px 宽的白条），
    /// 现场看到的就是「中间白区比边框大、边框被遮挡」，下拉框里的档案名也会一起丢。
    /// 这里逐边数深色像素：只要有一条边不是满幅，就说明复合又回去了。
    /// 矩形取自模板：<c>cbx_testwork_1</c> (132,2) 423×29、<c>tb_setsncode_1</c> (132,34) 423×33。
    /// </summary>
    [Fact]
    public void Render_InputControlsKeepWholeFrameAndContent()
    {
        using Bitmap bitmap = Decode(Render());

        AssertFrameComplete(bitmap, new Rectangle(132, 2, 423, 29), "档案下拉框");
        AssertFrameComplete(bitmap, new Rectangle(132, 34, 423, 33), "SN 输入框");

        // 下拉框左侧文字区：老程序这里显示当前档案名（模板占位符 {Archive}），
        // 内嵌编辑框一旦没被画上，这块就只剩白底。
        Assert.True(
            CountNonBackgroundPixels(bitmap, new Rectangle(140, 6, 200, 20)) > 20,
            "下拉框里没有画出档案名：内嵌编辑框在离屏复合时被吃掉了");
    }

    /// <summary>
    /// 输入框/下拉框的四条边必须一像素不差地画满。
    ///
    /// 现状是「偶发残缺」（同批 300 条里有的四边齐全、有的下边框计数为 0），
    /// 根源在 <c>DrawToBitmap</c> 的 WM_PRINT 对 SunnyUI 输入类控件本体不可靠；
    /// 改成自绘之后边框是确定性的 <c>DrawRectangle</c>，这里按「严格等于宽/高」钉死。
    /// </summary>
    [Fact]
    public void Render_InputFramesAreAlwaysDrawn()
    {
        using Bitmap bitmap = Decode(Render());

        AssertFrameExact(bitmap, new Rectangle(132, 2, 423, 29), "档案下拉框");
        AssertFrameExact(bitmap, new Rectangle(132, 34, 423, 33), "SN 输入框");
    }

    /// <summary>
    /// 文字左起点 = 左边框 + 6px（老程序实测：控件 x=132，文字从 x=138 起）。
    /// SN 框文字恒为空（<c>ShowText=false</c>），所以只验下拉框。
    /// </summary>
    [Fact]
    public void Render_InputTextStartsAtLegacyOffset()
    {
        using Bitmap bitmap = Decode(Render());

        Rectangle bounds = new(132, 2, 423, 29);
        int first = FirstTextPixelX(bitmap, bounds);

        Assert.True(first >= 0, "下拉框里没找到任何文字像素");
        // 起点允许 1~3px 的字形左侧留白（「档」字本身有 bearing），但不能贴着边框
        Assert.True(first >= 138 && first <= 141, $"下拉框文字左起点 = {first}，应为左边框 + 6 = 138");
    }

    /// <summary>下拉箭头：V 形两条斜线，落在右边框内侧（老程序实测中心在右边界内 15px）</summary>
    [Fact]
    public void Render_ComboDrawsArrow()
    {
        using Bitmap bitmap = Decode(Render());

        Rectangle bounds = new(132, 2, 423, 29);
        int count = CountNonBackgroundPixels(bitmap, new Rectangle(528, 10, 20, 13));

        Assert.True(count > 8, $"下拉框没有画出箭头（深色像素 {count} 个）");
        // 箭头必须在下拉框右半边：左侧文字区不该出现同样的深色块
        Assert.True(FirstTextPixelX(bitmap, bounds) < 528, "下拉框文字与箭头位置重叠");
    }

    /// <summary>自绘路径是确定性的：连续 5 次渲染都必须满足上面的边框断言（不留偶发）</summary>
    [Fact]
    public void Render_IsStableAcrossRepeatedCalls()
    {
        for (int i = 0; i < 5; i++)
        {
            using Bitmap bitmap = Decode(Render());
            AssertFrameExact(bitmap, new Rectangle(132, 2, 423, 29), $"档案下拉框（第 {i + 1} 次）");
            AssertFrameExact(bitmap, new Rectangle(132, 34, 423, 33), $"SN 输入框（第 {i + 1} 次）");
        }
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    /// <summary>四边都要是深色边框（允许圆角处各差 2px）</summary>
    private static void AssertFrameComplete(Bitmap bitmap, Rectangle bounds, string name)
    {
        (int top, int bottom, int left, int right) = CountFramePixels(bitmap, bounds);

        Assert.True(top >= bounds.Width - 2, $"{name} 上边框残缺：{top}/{bounds.Width}");
        Assert.True(bottom >= bounds.Width - 2, $"{name} 下边框残缺：{bottom}/{bounds.Width}");
        Assert.True(left >= bounds.Height - 2, $"{name} 左边框残缺：{left}/{bounds.Height}");
        Assert.True(right >= bounds.Height - 2, $"{name} 右边框残缺：{right}/{bounds.Height}");
    }

    /// <summary>
    /// 四边必须<b>一像素不差</b>地画满：自绘输入框是确定性的（<c>DrawRectangle</c> 四条边），
    /// 任何一边少 1px 都说明又被别的绘制盖住或自绘分支没走到。
    /// </summary>
    private static void AssertFrameExact(Bitmap bitmap, Rectangle bounds, string name)
    {
        (int top, int bottom, int left, int right) = CountFramePixels(bitmap, bounds);

        Assert.True(top == bounds.Width, $"{name} 上边框残缺：{top}/{bounds.Width}");
        Assert.True(bottom == bounds.Width, $"{name} 下边框残缺：{bottom}/{bounds.Width}");
        Assert.True(left == bounds.Height, $"{name} 左边框残缺：{left}/{bounds.Height}");
        Assert.True(right == bounds.Height, $"{name} 右边框残缺：{right}/{bounds.Height}");
    }

    private static (int Top, int Bottom, int Left, int Right) CountFramePixels(Bitmap bitmap, Rectangle bounds)
    {
        int top = 0, bottom = 0, left = 0, right = 0;
        for (int x = bounds.Left; x < bounds.Right; x++)
        {
            if (IsDark(bitmap, x, bounds.Top)) { top++; }
            if (IsDark(bitmap, x, bounds.Bottom - 1)) { bottom++; }
        }

        for (int y = bounds.Top; y < bounds.Bottom; y++)
        {
            if (IsDark(bitmap, bounds.Left, y)) { left++; }
            if (IsDark(bitmap, bounds.Right - 1, y)) { right++; }
        }

        return (top, bottom, left, right);
    }

    private static bool IsDark(Bitmap bitmap, int x, int y) => bitmap.GetPixel(x, y).R < 240;

    /// <summary>文字像素（#303030 及具抗锯齿过渡）：比边框混色（≈214）明显更深</summary>
    private static bool IsText(Bitmap bitmap, int x, int y)
    {
        Color pixel = bitmap.GetPixel(x, y);
        return pixel.R < 200 && pixel.G < 200 && pixel.B < 200;
    }

    /// <summary>输入框内部最左侧的文字像素 X（避开边框行/列），没文字返回 -1</summary>
    private static int FirstTextPixelX(Bitmap bitmap, Rectangle bounds)
    {
        for (int x = bounds.Left + 1; x < bounds.Right - 1; x++)
        {
            for (int y = bounds.Top + 2; y < bounds.Bottom - 2; y++)
            {
                if (IsText(bitmap, x, y))
                {
                    return x;
                }
            }
        }

        return -1;
    }

    /// <summary>单元格数值格式与实现一致（“F3” + Invariant：三位小数、补零），避免区域性小数点符差异干扰断言</summary>
    private static string Expected(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    private static byte[] Render()
    {
        List<string> warnings = [];
        byte[] png = LegacyWinFormsPanelCompositor.Render(
            Template(), Values(), Payload(), chartPng: null, sourceBackdropPath: null, warnings, CancellationToken.None);
        return png;
    }

    private static byte[] SolidChartPng(Color color)
    {
        using Bitmap bitmap = new(624, 389);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(color);
        }

        using MemoryStream stream = new();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    private static StationPanelTemplate Template()
        => StationPanelTemplateParser.Parse(TorqueLegacyStationPanelTemplateProvider.Instance.GetLegacyStationPanelTemplateJson());

    private static IReadOnlyDictionary<string, string> Values() => StationPanelText.BuildValues(
        new CaseRecord(@"C:\cases\SN1", "SN1", new DateTime(2026, 5, 6, 7, 8, 9), 1, "档案A", HasTestInfoFromFile: true),
        Payload());

    private static PersistencePayload Payload() => new()
    {
        SavedAt = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local),
        OverallOk = true,
        OverallLevel = "A",
        ItemResults =
        [
            new TestItemResult
            {
                ItemName = "±5N.mm",
                IsSuccess = true,
                IsJudged = true,
                IsOk = true,
                Level = "A",
                Value = 1.5,
                SortNumber = 1,
                ShouldPersist = true,
            },
        ],
    };

    private static Bitmap Decode(byte[] png)
    {
        using MemoryStream stream = new(png);
        using Image image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        return new Bitmap(image);
    }

    private static int CountGreenPixels(Bitmap bitmap, Rectangle area)
    {
        int count = 0;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                Color pixel = bitmap.GetPixel(x, y);
                if (pixel.G > pixel.R + 20 && pixel.G > pixel.B + 20)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static int CountNonBackgroundPixels(Bitmap bitmap, Rectangle area)
    {
        int count = 0;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                Color pixel = bitmap.GetPixel(x, y);
                if (pixel.R < 240 || pixel.G < 240 || pixel.B < 240)
                {
                    count++;
                }
            }
        }

        return count;
    }
}
