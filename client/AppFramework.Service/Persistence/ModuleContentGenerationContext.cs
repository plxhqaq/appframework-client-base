using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 模块自定义文件内容生成的运行时上下文（由 Service 层在 WriteFilesAsync 期间构建，
    /// 包含实际测试数据，供组合根适配器转换为 Module 层的 ModuleFileContentContext）。
    /// <para>
    /// 与 Module 层的 ModuleFileContentContext 字段对齐，但定义在 Service 层
    /// 以避免 Service → Module 循环引用。
    /// </para>
    /// </summary>
    public sealed record ModuleContentGenerationContext(
        string ArchiveName,
        string SerialNumber,
        string StationNumber,
        GraphExecutionResult? ExecutionResult,
        PersistencePayload? Payload,
        byte[]? ChartPng,
        byte[]? PanelPng,
        IReadOnlyDictionary<string, CurveData> Curves
    );
}
