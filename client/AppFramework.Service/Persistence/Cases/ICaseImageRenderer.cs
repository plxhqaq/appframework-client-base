using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 图像渲染所需的模块侧能力汇总（两个都是可选的，缺哪个就少一种图）。
    /// </summary>
    /// <param name="ChartSpec">图表规格提供者（null → 不生成图表图）</param>
    /// <param name="PanelTemplate">老结构面板模板提供者（null → 不生成老结构图像存档）</param>
    public sealed record CaseRenderSources(
        ICaseChartSpecProvider? ChartSpec,
        ILegacyStationPanelTemplateProvider? PanelTemplate);

    /// <summary>
    /// 一次图像渲染请求（全部是 POCO + PNG 字节，不含任何图形库类型）。
    /// </summary>
    /// <param name="TargetLayout">目标存盘结构（决定渲染后端）</param>
    /// <param name="ChartSpec">图表规格（null → 不生成图表图）</param>
    /// <param name="LegacyPanelTemplateJson">老结构面板模板 JSON（null → 不生成老结构面板图）</param>
    /// <param name="RenderChart">是否渲染图表图</param>
    /// <param name="RenderPanel">是否渲染工位面板图</param>
    /// <param name="Case">该条明细的测试信息</param>
    /// <param name="Payload">持久化载荷（面板里的测试项列表来自这里）</param>
    /// <param name="Inputs">数据链输入（曲线数据来源）</param>
    /// <param name="SourcePanelPngPath">可选降级：模板 SourceBackdrop 的底板（默认不用）</param>
    public sealed record CaseImageRequest(
        CaseStorageLayout TargetLayout,
        CaseChartSpec? ChartSpec,
        string? LegacyPanelTemplateJson,
        bool RenderChart,
        bool RenderPanel,
        CaseRecord Case,
        PersistencePayload Payload,
        IReadOnlyDictionary<string, CurveData> Inputs,
        string? SourcePanelPngPath);

    /// <summary>
    /// 图像渲染结果（图像是副产物：失败只记 warning，不影响测试数据写盘）。
    /// </summary>
    /// <param name="ChartPng">图表 PNG</param>
    /// <param name="PanelPng">工位面板 PNG</param>
    /// <param name="Warnings">非致命问题（已本地化文案）</param>
    /// <param name="ChartRenderMs">图表渲染耗时(ms)（分段计时用；0 = 未统计）</param>
    /// <param name="PanelRenderMs">工位面板渲染耗时(ms)（分段计时用；0 = 未统计）</param>
    public sealed record CaseImages(
        byte[]? ChartPng,
        byte[]? PanelPng,
        IReadOnlyList<string> Warnings,
        long ChartRenderMs = 0,
        long PanelRenderMs = 0)
    {
        /// <summary>空结果</summary>
        public static CaseImages Empty { get; } = new(null, null, []);
    }

    /// <summary>
    /// 图像渲染器（渲染工程实现，宿主注入）。
    /// <para>
    /// <c>AppFramework.Service</c> <b>不引用</b> WPF / WinForms / ZedGraph / ScottPlot：
    /// 契约与 POCO 在这里，具体后端在 <c>AppFramework.Rendering</c>（依赖倒置）。
    /// 单元测试用 Fake 实现即可跑编排器，不需要任何图形环境。
    /// </para>
    /// </summary>
    public interface ICaseImageRenderer
    {
        /// <summary>渲染一张或多张图</summary>
        /// <param name="request">渲染请求</param>
        /// <param name="token">取消令牌</param>
        CaseImages Render(CaseImageRequest request, CancellationToken token);
    }
}
