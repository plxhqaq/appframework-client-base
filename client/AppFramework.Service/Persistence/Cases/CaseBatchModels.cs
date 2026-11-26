namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 单条明细的处理结果状态。
    /// </summary>
    public enum CaseBatchItemStatus
    {
        /// <summary>成功</summary>
        Succeeded = 0,

        /// <summary>跳过（源数据不满足条件，如无总曲线/曲线读不了）</summary>
        Skipped = 1,

        /// <summary>失败（可诊断的错误，如切段数不符/缺数据源/写盘异常）</summary>
        Failed = 2,

        /// <summary>因取消未执行</summary>
        Cancelled = 3
    }

    /// <summary>
    /// 批量导出选项。
    /// </summary>
    /// <param name="SourceLayout">源存盘结构（按目录扫描时用于识别明细）</param>
    /// <param name="TargetLayout">目标存盘结构</param>
    /// <param name="TargetRoot">目标导出根目录</param>
    /// <param name="ArchiveNameFallback">当前数据链所在档案名（非空即以它为准，不从源路径截取；为空才按路径兜底）</param>
    /// <param name="RenderImages">是否按新曲线重新生成图像（图表 + 工位面板）</param>
    /// <param name="RenderPanelImage">是否生成工位面板图（图像存档与 xlsx 嵌图需要）</param>
    /// <param name="ChartRange">
    /// 图表显示范围（null = 自动缩放，按曲线数据自适应；固定模式才覆盖模块声明的范围）。
    /// 只影响本批次产出的图表图，不改档案与数据链。
    /// </param>
    public sealed record CaseBatchOptions(
        CaseStorageLayout SourceLayout,
        CaseStorageLayout TargetLayout,
        string TargetRoot,
        string? ArchiveNameFallback,
        bool RenderImages = true,
        bool RenderPanelImage = true,
        CaseChartRange? ChartRange = null);

    /// <summary>
    /// 单条明细的处理结果。
    /// </summary>
    /// <param name="CaseDirectory">源明细目录</param>
    /// <param name="SerialNumber">产品序列号</param>
    /// <param name="RecordTime">测试完成时间（取自被导入数据）</param>
    /// <param name="Status">状态</param>
    /// <param name="OutputDirectory">输出目录（成功时有值）</param>
    /// <param name="Error">失败/跳过原因（已本地化文案）</param>
    /// <param name="Warnings">非致命问题（图像失败等，不改变 <paramref name="Status"/>)</param>
    public sealed record CaseBatchItemResult(
        string CaseDirectory,
        string SerialNumber,
        DateTime RecordTime,
        CaseBatchItemStatus Status,
        string? OutputDirectory = null,
        string? Error = null,
        IReadOnlyList<string>? Warnings = null);

    /// <summary>
    /// 进度通知（只传标量，不传曲线，避免大对象驻留）。
    /// </summary>
    /// <param name="Completed">已完成条数</param>
    /// <param name="Total">总条数</param>
    /// <param name="CurrentSerial">当前处理的序列号</param>
    /// <param name="LastItem">刚处理完的那一条（可为 null）</param>
    public sealed record CaseBatchProgress(int Completed, int Total, string CurrentSerial, CaseBatchItemResult? LastItem);

    /// <summary>
    /// 批量导出分段耗时（毫秒）。只用于度量与导出摘要，不参与任何业务判定。
    /// </summary>
    /// <param name="TotalMs">整批总耗时</param>
    /// <param name="ReadMs">读总曲线 + 模块切段</param>
    /// <param name="ExecuteMs">数据链执行</param>
    /// <param name="RenderChartMs">图表渲染</param>
    /// <param name="RenderPanelMs">工位面板合成</param>
    /// <param name="WriteMs">写盘（全部产物）</param>
    public sealed record CaseBatchTiming(
        long TotalMs,
        long ReadMs,
        long ExecuteMs,
        long RenderChartMs,
        long RenderPanelMs,
        long WriteMs);

    /// <summary>
    /// 批量导出汇总。
    /// </summary>
    /// <param name="Items">逐条结果（按执行顺序）</param>
    /// <param name="Cancelled">是否被取消</param>
    /// <param name="FatalError">整体异常（已本地化文案；逐条失败不记在这里）</param>
    /// <param name="Timing">分段耗时（内存源单条导出时不统计，为 null）</param>
    public sealed record CaseBatchSummary(
        IReadOnlyList<CaseBatchItemResult> Items,
        bool Cancelled,
        string? FatalError,
        CaseBatchTiming? Timing = null)
    {
        /// <summary>成功条数</summary>
        public int SucceededCount => Items.Count(item => item.Status == CaseBatchItemStatus.Succeeded);

        /// <summary>跳过条数</summary>
        public int SkippedCount => Items.Count(item => item.Status == CaseBatchItemStatus.Skipped);

        /// <summary>失败条数</summary>
        public int FailedCount => Items.Count(item => item.Status == CaseBatchItemStatus.Failed);

        /// <summary>取消条数</summary>
        public int CancelledCount => Items.Count(item => item.Status == CaseBatchItemStatus.Cancelled);
    }
}
