using System.Drawing;
using System.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.TorqueTest.Case;
using AppFramework.Rendering.Charts;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Rendering.Tests;

/// <summary>
/// 图像流水线（<see cref="CaseImagePipeline"/>）的后端选择与降级护栏。
///
/// 为什么值得测：图像是副产物，需求要求「日志里能看到为什么没图」而不是整条导出失败。
/// 这里钉住：老/新两套后端各自走对（尺寸能反证后端选对了）、
/// 无面板模板 / 后端抛异常 / 未注册后端 三种情形都只记 warning 且返回 null 字节、
/// 以及 <c>RenderChart=false</c> 时确实不渲染图表。
/// </summary>
public sealed class CaseImagePipelineTests
{
    [Fact]
    public void Render_LegacyLayout_UsesZedGraphAndWinFormsPanel()
    {
        CaseImages images = new CaseImagePipeline().Render(Request(CaseStorageLayout.Legacy), CancellationToken.None);

        Assert.NotNull(images.ChartPng);
        Assert.NotNull(images.PanelPng);
        // 尺寸反证后端选对了：老结构图表 624×389（ZedGraph = zedGraphControl1.Size），
        // 面板 631×928（= 老程序截图口径 panel_workstation_N 单工位面板）
        Assert.Equal(
            new Size(ZedGraphCaseChartRenderer.DefaultWidth, ZedGraphCaseChartRenderer.DefaultHeight),
            SizeOf(images.ChartPng!));
        Assert.Equal(new Size(631, 928), SizeOf(images.PanelPng!));
        Assert.Empty(images.Warnings);
    }

    [Fact]
    public void Render_CurrentLayout_UsesScottPlotAndDataPanel()
    {
        // 模块规格里的画布尺寸是老程序口径（624×389），此处刻意清成 0，
        // 验证「0 → 后端默认」这条回退路径：新结构走 ScottPlot 默认 1280×720，
        // 与老结构 624×389 刚好区分开，尺寸即能反证后端选对了。
        CaseImageRequest legacyCanvas = Request(CaseStorageLayout.Current);
        CaseChartSpec spec = legacyCanvas.ChartSpec!;
        CaseImageRequest request = legacyCanvas with
        {
            ChartSpec = spec with { CanvasWidth = 0, CanvasHeight = 0 },
        };

        CaseImages images = new CaseImagePipeline().Render(request, CancellationToken.None);

        Assert.NotNull(images.ChartPng);
        Assert.NotNull(images.PanelPng);
        Assert.Equal(
            new Size(ScottPlotCaseChartRenderer.DefaultWidth, ScottPlotCaseChartRenderer.DefaultHeight),
            SizeOf(images.ChartPng!));
        Assert.Empty(images.Warnings);
    }

    [Fact]
    public void Render_LegacyWithoutPanelTemplate_KeepsChartAndWarns()
    {
        CaseImageRequest request = Request(CaseStorageLayout.Legacy) with { LegacyPanelTemplateJson = null };

        CaseImages images = new CaseImagePipeline().Render(request, CancellationToken.None);

        Assert.NotNull(images.ChartPng);
        Assert.Null(images.PanelPng);
        Assert.NotEmpty(images.Warnings);
    }

    [Fact]
    public void Render_ChartBackendThrows_DoesNotPropagateAndWarns()
    {
        CaseImagePipeline pipeline = new(new Dictionary<CaseStorageLayout, ICaseChartRenderer>
        {
            [CaseStorageLayout.Legacy] = new ThrowingChartRenderer(),
            [CaseStorageLayout.Current] = new ThrowingChartRenderer(),
        });

        CaseImages images = pipeline.Render(Request(CaseStorageLayout.Current), CancellationToken.None);

        // 图表失败不影响面板；两类产物都不抛异常，只记 warning
        Assert.Null(images.ChartPng);
        Assert.NotEmpty(images.Warnings);
    }

    [Fact]
    public void Render_UnregisteredLayout_WarnsInsteadOfThrowing()
    {
        CaseImagePipeline pipeline = new(new Dictionary<CaseStorageLayout, ICaseChartRenderer>
        {
            [CaseStorageLayout.Current] = new ScottPlotCaseChartRenderer(),
        });

        CaseImages images = pipeline.Render(Request(CaseStorageLayout.Legacy), CancellationToken.None);

        Assert.Null(images.ChartPng);
        Assert.NotEmpty(images.Warnings);
    }

    [Fact]
    public void Render_WithoutChartSpec_SkipsChartSilently()
    {
        // 模块未提供图表规格：这不算错误（模块可以「先接批量导出，后补图像」）
        CaseImageRequest request = Request(CaseStorageLayout.Current) with { ChartSpec = null };

        CaseImages images = new CaseImagePipeline().Render(request, CancellationToken.None);

        Assert.Null(images.ChartPng);
        Assert.Empty(images.Warnings);
    }

    [Fact]
    public void Render_RenderChartFalse_ReturnsPanelOnly()
    {
        CaseImageRequest request = Request(CaseStorageLayout.Legacy) with { RenderChart = false };

        CaseImages images = new CaseImagePipeline().Render(request, CancellationToken.None);

        Assert.Null(images.ChartPng);
        Assert.NotNull(images.PanelPng);
    }

    [Fact]
    public void Render_RenderPanelFalse_ReturnsChartOnly()
    {
        CaseImageRequest request = Request(CaseStorageLayout.Legacy) with { RenderPanel = false };

        CaseImages images = new CaseImagePipeline().Render(request, CancellationToken.None);

        Assert.NotNull(images.ChartPng);
        Assert.Null(images.PanelPng);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    /// <summary>图表后端故意抛异常（模拟 ZedGraph/ScottPlot 内部故障）</summary>
    private sealed class ThrowingChartRenderer : ICaseChartRenderer
    {
        public byte[] Render(CaseChartSpec spec, IReadOnlyList<CaseChartCurveData> curves, CancellationToken token)
            => throw new InvalidOperationException("模拟图表后端故障");
    }

    private static CaseImageRequest Request(CaseStorageLayout layout)
    {
        CaseChartRenderContext context = new(
            "SN1", 1, "档案A", new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local), layout);

        return new CaseImageRequest(
            TargetLayout: layout,
            ChartSpec: TorqueCaseChartSpecProvider.Instance.GetChartSpec(context),
            LegacyPanelTemplateJson: TorqueLegacyStationPanelTemplateProvider.Instance.GetLegacyStationPanelTemplateJson(),
            RenderChart: true,
            RenderPanel: true,
            Case: new CaseRecord(@"C:\cases\SN1", "SN1", context.RecordTime, 1, "档案A", HasTestInfoFromFile: true),
            Payload: Payload(),
            Inputs: Inputs(),
            SourcePanelPngPath: null);
    }

    private static IReadOnlyDictionary<string, CurveData> Inputs() => new Dictionary<string, CurveData>(StringComparer.Ordinal)
    {
        ["Go"] = new CurveData([0, 1, 2, 3], [0, 10, 20, 30]),
        ["Back"] = new CurveData([2, 1, 0], [150, 250, 350]),
        ["Total"] = new CurveData([0, 1, 2, 3, 2, 1, 0], [0, 10, 20, 30, 150, 250, 350]),
    };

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

    private static Size SizeOf(byte[] png)
    {
        using MemoryStream stream = new(png);
        using Image image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        return image.Size;
    }
}
