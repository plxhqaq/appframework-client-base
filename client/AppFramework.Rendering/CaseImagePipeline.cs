using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Rendering.Charts;
using AppFramework.Rendering.Panels;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Rendering
{
    /// <summary>
    /// 批量导出图像流水线：<see cref="ICaseImageRenderer"/> 的唯一实现，也是渲染工程对外的唯一入口。
    /// <para>
    /// 按目标存盘结构选择后端：
    /// 老结构 → ZedGraph 图表 + 真实 WinForms 控件离屏复刻整机面板；
    /// 新结构 → ScottPlot 图表 + 离屏 WPF 数据面板。
    /// 模块只提供「图表参数 + 面板模板 JSON」，一行渲染代码都不用写。
    /// </para>
    /// <para>
    /// 每个后端单独 try/catch：图像是副产物，失败只把对应字节置 null 并追加一条 warning，
    /// 绝不阻断测试数据写盘（主产物）。
    /// </para>
    /// </summary>
    public sealed class CaseImagePipeline : ICaseImageRenderer
    {
        private const string ChartKindKey = "PRV_BatchChartKind";
        private const string PanelKindKey = "PRV_BatchPanelKind";

        /// <summary>图表后端注册表（未来加第三种结构只改注入处）</summary>
        private readonly ConcurrentDictionary<CaseStorageLayout, ICaseChartRenderer> _chartRenderers;

        /// <summary>用默认后端组合创建（老结构 = ZedGraph，新结构 = ScottPlot）</summary>
        public CaseImagePipeline()
            : this(new Dictionary<CaseStorageLayout, ICaseChartRenderer>
            {
                [CaseStorageLayout.Legacy] = new ZedGraphCaseChartRenderer(),
                [CaseStorageLayout.Current] = new ScottPlotCaseChartRenderer()
            })
        {
        }

        /// <summary>用自定义图表后端组合创建（单测与扩展用）</summary>
        /// <param name="chartRenderers">按目标结构注册的图表后端</param>
        public CaseImagePipeline(IReadOnlyDictionary<CaseStorageLayout, ICaseChartRenderer> chartRenderers)
        {
            ArgumentNullException.ThrowIfNull(chartRenderers);
            _chartRenderers = new ConcurrentDictionary<CaseStorageLayout, ICaseChartRenderer>(chartRenderers);
        }

        /// <inheritdoc />
        public CaseImages Render(CaseImageRequest request, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);

            List<string> warnings = [];
            byte[]? chartPng = null;
            byte[]? panelPng = null;
            long chartMs = 0;
            long panelMs = 0;

            if (request.RenderChart)
            {
                Stopwatch watch = Stopwatch.StartNew();
                try
                {
                    chartPng = RenderChart(request, warnings, token);
                }
                finally
                {
                    // 分段计时（批量导出日志用）：图表与面板分开，便于定位到底哪一侧慢
                    chartMs = watch.ElapsedMilliseconds;
                }
            }

            if (request.RenderPanel)
            {
                Stopwatch watch = Stopwatch.StartNew();
                try
                {
                    panelPng = RenderPanel(request, chartPng, warnings, token);
                }
                finally
                {
                    panelMs = watch.ElapsedMilliseconds;
                }
            }

            return new CaseImages(chartPng, panelPng, warnings, chartMs, panelMs);
        }

        private byte[]? RenderChart(CaseImageRequest request, List<string> warnings, CancellationToken token)
        {
            if (request.ChartSpec is null)
            {
                // 模块未提供图表规格：不生成图表图（模块可以「先接批量导出，后补图像」）
                return null;
            }

            if (!_chartRenderers.TryGetValue(request.TargetLayout, out ICaseChartRenderer? renderer) || renderer is null)
            {
                warnings.Add(string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchWarnImageFormat"],
                    LanguageManager.Instance[ChartKindKey],
                    string.Format(CultureInfo.CurrentCulture, "未注册 {0} 结构的图表渲染后端", request.TargetLayout)));
                return null;
            }

            try
            {
                IReadOnlyList<CaseChartCurveData> curves = CaseChartDataResolver.Resolve(
                    request.ChartSpec, request.Inputs, warnings);

                // 运行期标注点（拐点/峰谷）由框架注入规格：模块只声明静态外壳。
                // 注入不筛 IsHidden——老程序的「界面显示」只控制输出列表，不控制曲线标点；
                // 但只收拐点/局部峰谷（按上游算法节点 ToolId 过滤，与老程序一致）。
                // 新结构 ScottPlot 后端不消费 Markers，注入与否不影响其出图。
                CaseChartSpec spec = request.ChartSpec with
                {
                    Markers = CaseChartMarkerCollector.Collect(request.Payload.ItemResults)
                };
                return renderer.Render(spec, curves, token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                warnings.Add(FormatImageFailure(ChartKindKey, ex));
                return null;
            }
        }

        private static byte[]? RenderPanel(
            CaseImageRequest request, byte[]? chartPng, List<string> warnings, CancellationToken token)
        {
            try
            {
                if (request.TargetLayout == CaseStorageLayout.Legacy)
                {
                    if (string.IsNullOrWhiteSpace(request.LegacyPanelTemplateJson))
                    {
                        // 模块未提供老程序面板模板：不生成 图像存档\运行轮次_*.png，测试数据照写
                        warnings.Add(LanguageManager.Instance["PRV_BatchWarnNoPanelTemplate"]);
                        return null;
                    }

                    // 同一份模板 JSON 在批量导出中每条明细都要解析一次 → 走进程内缓存（模板不可变）
                    StationPanelTemplate template = StationPanelTemplateParser.ParseCached(request.LegacyPanelTemplateJson!);
                    return LegacyWinFormsPanelCompositor.Render(
                        template,
                        StationPanelText.BuildValues(request.Case, request.Payload),
                        request.Payload,
                        chartPng,
                        request.SourcePanelPngPath,
                        warnings,
                        token);
                }

                return CurrentRecordPanelCompositor.Render(request, chartPng, warnings, token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                warnings.Add(FormatImageFailure(PanelKindKey, ex));
                return null;
            }
        }

        private static string FormatImageFailure(string kindKey, Exception ex)
        {
            return string.Format(
                CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_BatchWarnImageFormat"],
                LanguageManager.Instance[kindKey],
                ex.Message);
        }
    }
}
