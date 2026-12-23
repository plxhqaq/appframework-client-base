using AppFramework.Data.Processing.Models;
using AppFramework.Module;

namespace AppFramework.Module.InsulationResistance.UI;

/// <summary>
/// 绝缘电阻模块持久化贡献：单值 OK/NG 类结果，存盘与历史导出均由模块自定义简化 CSV，
/// 不再写入框架通用模板中的 X/Y/等级等冗余列。
/// </summary>
internal sealed class InsulationResistancePersistenceContribution : IModulePersistenceContribution
{
    public static InsulationResistancePersistenceContribution Instance { get; } = new();

    public IReadOnlySet<PersistenceContentKind> DeclaredContentKinds { get; } =
        new HashSet<PersistenceContentKind> { PersistenceContentKind.All };

    public IReadOnlyList<IModuleFileContentProvider> FileContentProviders { get; } = [];

    public IReadOnlyList<ExportColumnDescriptor> ExtraExportColumns { get; } = [];

    public IReadOnlyList<PreviewTabDescriptor> PreviewTabs { get; } = [];

    public IReadOnlyList<FileContentItem> CreateExportFiles(ModuleExportContext context) =>
    [
        new FileContentItem(
            SimpleModuleStorageLayout.ResolveResultRelativePath(context.SerialNumber, context.RecordTime),
            SimpleResultCsv.Build(
                context.ArchiveName,
                context.SerialNumber,
                context.StationNumber,
                context.RecordTime,
                context.Payload?.ItemResults,
                context.Payload?.OverallOk ?? context.ExecutionResult?.OverallOk ?? false))
    ];

    public IReadOnlyList<FileContentItem>? CreateSaveFiles(ModuleSaveContext context) =>
    [
        new FileContentItem(
            SimpleModuleStorageLayout.ResolveResultRelativePath(context.SerialNumber, context.RecordTime),
            SimpleResultCsv.Build(
                context.ArchiveName,
                context.SerialNumber,
                context.StationNumber,
                context.RecordTime,
                context.Payload?.ItemResults,
                context.ExecutionResult?.OverallOk ?? context.Payload?.OverallOk ?? false))
    ];

    public IReadOnlyList<FileContentItem> CreateSummaryFiles(ModuleSummaryContext context) =>
        SimpleSummaryCsv.CreateSummaryFiles(context);

    public string? ResolveRunDirectory(ModuleRunLayoutContext context) =>
        SimpleModuleStorageLayout.ResolveRunDirectory(context);
}
