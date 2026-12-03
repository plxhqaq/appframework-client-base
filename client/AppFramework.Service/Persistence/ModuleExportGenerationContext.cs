using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 模块导出文件生成的运行时上下文（由导出器构建，供组合根适配到 Module 层）。
    /// </summary>
    public sealed record ModuleExportGenerationContext(
        string ModuleId,
        string ArchiveName,
        string SerialNumber,
        string StationNumber,
        DateTime RecordTime,
        string? TestFileSavePath,
        GraphExecutionResult? ExecutionResult,
        PersistencePayload? Payload,
        byte[]? ChartPng,
        byte[]? PanelPng,
        IReadOnlyDictionary<string, CurveData> Curves
    );
}
