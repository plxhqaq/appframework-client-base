using System.Drawing;
using System.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.TorqueTest.Case;
using AppFramework.Rendering.Charts;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Rendering.Tests.Charts;

/// <summary>
/// 老结构图表后端（<see cref="ZedGraphCaseChartRenderer"/>）的产物护栏。
///
/// 为什么不能只断言「没抛异常」：ZedGraph 在加载失败/参数错位时会安静地画出一张白图，
/// 那种图照样是合法 PNG、尺寸也正确，现场却是「导出的图是空白」。
/// 因此这里同时钉住四件事：尺寸 = 老程序画布、内容非空（有非背景像素）、
/// 描边颜色确实出现（红/蓝曲线画上了）、以及同数据重复渲染字节一致（可复现）。
/// </summary>
public sealed class ZedGraphCaseChartRendererTests
{
    [Fact]
    public void Render_ProducesPngAtLegacyCanvasSize()
    {
        (CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves) = BuildInputs();

        byte[] png = new ZedGraphCaseChartRenderer().Render(spec, curves, CancellationToken.None);

        Assert.NotEmpty(png);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4));

        using Bitmap bitmap = Decode(png);
        Assert.Equal(ZedGraphCaseChartRenderer.DefaultWidth, bitmap.Width);
        Assert.Equal(ZedGraphCaseChartRenderer.DefaultHeight, bitmap.Height);
    }

    [Fact]
    public void Render_DrawsCurvesNotBlankCanvas()
    {
        (CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves) = BuildInputs();

        byte[] png = new ZedGraphCaseChartRenderer().Render(spec, curves, CancellationToken.None);

        using Bitmap bitmap = Decode(png);
        Assert.True(CountNonBackgroundPixels(bitmap) > 1000, "图表几乎全白：曲线/坐标轴/标题都没画上");
    }

    [Fact]
    public void Render_DrawsForwardAndReturnCurvesInTheirOwnColors()
    {
        (CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves) = BuildInputs();

        using Bitmap bitmap = Decode(new ZedGraphCaseChartRenderer().Render(spec, curves, CancellationToken.None));

        // 去程红、回程蓝：两种颜色都必须出现（防止把两条曲线画成同色或漏画一条）
        (int red, int blue) = CountCurveColorPixels(bitmap);
        Assert.True(red > 20, $"未找到红色（去程）曲线像素（实际 {red} 个）");
        Assert.True(blue > 20, $"未找到蓝色（回程）曲线像素（实际 {blue} 个）");
    }

    [Fact]
    public void Render_IsDeterministic()
    {
        (CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves) = BuildInputs();
        ZedGraphCaseChartRenderer renderer = new();

        byte[] first = renderer.Render(spec, curves, CancellationToken.None);
        byte[] second = renderer.Render(spec, curves, CancellationToken.None);

        Assert.Equal(first.Length, second.Length);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Render_HonorsCancellation()
    {
        (CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves) = BuildInputs();
        using CancellationTokenSource cts = new();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => new ZedGraphCaseChartRenderer().Render(spec, curves, cts.Token));
    }

    [Fact]
    public void Render_DrawsInjectedMarkers()
    {
        // 运行期注入的标注点（拐点/峰谷）必须真的画到图上，且不受「隐藏项」影响。
        // 符号用洋红、文字色用青色：老程序只画点、不写项名，所以「带标注点」与「不带标注点」
        // 两张图的青色（#00FFFF 量级）像素数必须完全相同 —— 坐标轴/网格等固有像素两边一致，
        // 一旦又画出项名文字，带标注点的那张就会多出一堆青色像素。
        IReadOnlyDictionary<string, CurveData> inputs = new Dictionary<string, CurveData>(StringComparer.Ordinal)
        {
            ["Go"] = new CurveData([0, 5, 10], [0, 50, 100]),
        };
        CaseChartSpec spec = MarkerSpec(includeMarker: true);
        CaseChartSpec blank = MarkerSpec(includeMarker: false);
        ZedGraphCaseChartRenderer renderer = new();

        using Bitmap bitmap = Decode(renderer.Render(
            spec, CaseChartDataResolver.Resolve(spec, inputs, warnings: null), CancellationToken.None));
        using Bitmap blankBitmap = Decode(renderer.Render(
            blank, CaseChartDataResolver.Resolve(blank, inputs, warnings: null), CancellationToken.None));

        int symbolPixels = CountPixels(bitmap, pixel => pixel.R > 150 && pixel.B > 150 && pixel.G < 90);
        Assert.True(symbolPixels > 5, $"标注点符号没画上（洋红像素 {symbolPixels} 个）");

        int labelPixels = CountPixels(bitmap, pixel => pixel.G > 150 && pixel.B > 150 && pixel.R < 90);
        int blankLabelPixels = CountPixels(blankBitmap, pixel => pixel.G > 150 && pixel.B > 150 && pixel.R < 90);
        Assert.Equal(blankLabelPixels, labelPixels);
    }

    /// <summary>标注层验证图：一条曲线 + 可选一个标注点（符号洋红、项名色青色）。</summary>
    private static CaseChartSpec MarkerSpec(bool includeMarker) => new(
        "标注", "角度", "扭矩", 0, 10, 0, 100,
        CanvasWidth: 624,
        CanvasHeight: 389,
        Curves: [new CaseChartCurve("总曲线", "Go", "#0000FF")],
        Markers: includeMarker ? [new CaseChartMarker("Z0", 5, 50, "#FF00FF", "#00FFFF")] : []);

    [Fact]
    public void Resolve_SkipsMissingSourceAndWarns()
    {
        // 数据源缺失只跳过该曲线（模块可以声明「只有某种结构才有」的曲线），不是错误
        CaseChartSpec spec = TorqueCaseChartSpecProvider.Instance.GetChartSpec(Context());
        List<string> warnings = [];
        Dictionary<string, CurveData> inputs = new(StringComparer.Ordinal)
        {
            ["Go"] = new CurveData([0, 1, 2], [0, 10, 20]),
            // Back 故意不给
        };

        IReadOnlyList<CaseChartCurveData> curves = CaseChartDataResolver.Resolve(
            spec, inputs, warnings);

        Assert.DoesNotContain(curves, curve => curve.Curve.SourceKey == "Back");
        Assert.Contains(curves, curve => curve.Curve.SourceKey == "Go");
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void Resolve_SkipsMarkerSeriesWithoutWarning()
    {
        // 规格里的「拐点」曲线只是标注点系列的样式载体：静态数据链里没有它，但它既不是
        // 「缺失数据源」（不该报 warning），也不能合成成「段切点」——
        // 老程序只有在那个位置真有测试项时才打点，按去/回程转折处补点会凭空多一颗圆点
        // （实测 4S4Y0F8JB00676 在 X≈18.6° 的去/回程转折处多出一颗）。
        CaseChartSpec spec = TorqueCaseChartSpecProvider.Instance.GetChartSpec(Context());
        List<string> warnings = [];

        IReadOnlyList<CaseChartCurveData> curves = CaseChartDataResolver.Resolve(spec, SampleInputs(), warnings);

        Assert.Equal(new[] { "Go", "Back" }, curves.Select(curve => curve.Curve.SourceKey));
        Assert.Empty(warnings);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    internal static CaseChartRenderContext Context() => new(
        "SN-TEST", 1, "档案A", new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local), CaseStorageLayout.Legacy);

    /// <summary>去程 + 回程的真实形状（X 先增后减），拐点落在回程首点</summary>
    internal static IReadOnlyDictionary<string, CurveData> SampleInputs() => new Dictionary<string, CurveData>(StringComparer.Ordinal)
    {
        ["Go"] = new CurveData([0, 1, 2, 3], [0, 10, 20, 30]),
        ["Back"] = new CurveData([2, 1, 0], [150, 250, 350]),
        ["Total"] = new CurveData([0, 1, 2, 3, 2, 1, 0], [0, 10, 20, 30, 150, 250, 350]),
    };

    private static (CaseChartSpec Spec, IReadOnlyList<CaseChartCurveData> Curves) BuildInputs()
    {
        CaseChartSpec spec = TorqueCaseChartSpecProvider.Instance.GetChartSpec(Context());
        IReadOnlyList<CaseChartCurveData> curves = CaseChartDataResolver.Resolve(
            spec, SampleInputs(), warnings: null);
        return (spec, curves);
    }

    private static Bitmap Decode(byte[] png)
    {
        using MemoryStream stream = new(png);
        using Image image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        return new Bitmap(image);
    }

    /// <summary>统计满足颜色条件的像素（标注层验证用：只看通道占优，容忍抗锯齿混色）</summary>
    private static int CountPixels(Bitmap bitmap, Func<Color, bool> match)
    {
        int count = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (match(bitmap.GetPixel(x, y)))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>抽样统计非背景（非白）像素，避免 86 万次 GetPixel 拖慢测试</summary>
    private static int CountNonBackgroundPixels(Bitmap bitmap)
    {
        int count = 0;
        for (int y = 0; y < bitmap.Height; y += 3)
        {
            for (int x = 0; x < bitmap.Width; x += 3)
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

    /// <summary>
    /// 单次扫描同时统计红色/蓝色像素。
    /// <para>
    /// 不用「纯红」阈值：老程序曲线是不透明纯色、线宽 1px 且开启抗锯齿，细线边缘会被混成浅红
    /// （如 255,150,150），沿用 R&gt;180 且 G&lt;90 会漏判成「曲线没画」。这里改用「通道占优」
    /// ——R 明显高于 G/B 且亮度足够，既能容忍抗锯齿混色，也不会把黑色坐标轴/文字算进来。
    /// </para>
    /// </summary>
    private static (int Red, int Blue) CountCurveColorPixels(Bitmap bitmap)
    {
        int red = 0;
        int blue = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color pixel = bitmap.GetPixel(x, y);
                if (pixel.R > 150 && pixel.R - Math.Max(pixel.G, pixel.B) > 60)
                {
                    red++;
                }
                else if (pixel.B > 150 && pixel.B - Math.Max(pixel.R, pixel.G) > 60)
                {
                    blue++;
                }
            }
        }

        return (red, blue);
    }
}
