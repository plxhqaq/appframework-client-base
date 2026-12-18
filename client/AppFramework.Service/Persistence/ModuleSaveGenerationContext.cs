using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 模块自定义存盘文件生成的运行时上下文（由 Service 层在 WriteFilesAsync 期间构建，
    /// 供组合根适配器转换为 Module 层的 ModuleSaveContext）。
    /// 定义在 Service 层以避免 Service → Module 循环引用。
    /// </summary>
    public sealed record ModuleSaveGenerationContext(
        string ArchiveName,
        string SerialNumber,
        string StationNumber,
        DateTime RecordTime,
        string RunDirectoryName,
        GraphExecutionResult? ExecutionResult,
        PersistencePayload? Payload,
        byte[]? ChartPng,
        byte[]? PanelPng,
        IReadOnlyDictionary<string, CurveData> Curves
    );
}
