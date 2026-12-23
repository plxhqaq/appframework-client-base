using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Module
{
    /// <summary>
    /// 模块持久化贡献接口。
    /// 模块通过此接口声明自己的持久化需求。
    /// </summary>
    public interface IModulePersistenceContribution
    {
        /// <summary>
        /// 声明本模块需要持久化的内容类别集合。
        /// 框架据此决定是否调用对应的写入器。
        /// </summary>
        IReadOnlySet<PersistenceContentKind> DeclaredContentKinds { get; }

        /// <summary>
        /// 模块专属的文件内容提供者列表。
        /// 返回空 = 使用框架默认行为（向后兼容）。
        /// </summary>
        IReadOnlyList<IModuleFileContentProvider> FileContentProviders { get; }

        /// <summary>
        /// 模块专属的导出列定义（扩展通用信息 CSV）。
        /// 返回空 = 不扩展。
        /// </summary>
        IReadOnlyList<ExportColumnDescriptor> ExtraExportColumns { get; }

        /// <summary>
        /// 模块专属的历史预览页签配置。
        /// 返回空 = 使用框架默认页签集合。
        /// </summary>
        IReadOnlyList<PreviewTabDescriptor> PreviewTabs { get; }

        /// <summary>
        /// 模块专属的导出文件内容（Zip 导出时按记录调用）。
        /// 返回空 = 使用框架默认导出（持久化载荷镜像）。
        /// 相对路径以记录目录为根，由框架负责安全校验与落盘。
        /// </summary>
        IReadOnlyList<FileContentItem> CreateExportFiles(ModuleExportContext context) => [];

        /// <summary>
        /// 模块专属的存盘文件内容与目录结构（实时存盘时调用）。
        /// 返回 null = 使用框架默认存盘模板（曲线/点/数值/详细数据/截图/汇总）。
        /// 返回集合（可为空）则完全由模块决定本次测试目录内的目录结构与文件内容，框架不再写入默认模板和滚动汇总。
        /// 相对路径以本次测试目录为根，由框架负责安全校验与落盘。
        /// </summary>
        IReadOnlyList<FileContentItem>? CreateSaveFiles(ModuleSaveContext context) => null;

        /// <summary>
        /// 模块专属的分层汇总文件（实时存盘追加 / Zip 导出全量生成）。
        /// 返回空 = 不生成模块汇总；相对路径以 RootPath 为根，由框架负责安全校验与落盘。
        /// </summary>
        IReadOnlyList<FileContentItem> CreateSummaryFiles(ModuleSummaryContext context) => [];

        /// <summary>
        /// 模块自定义本次测试目录的相对路径（相对保存根目录）；返回 null = 使用框架默认目录
        /// （{档案}/{yyyy}/{MM}/{dd}/{N}#工位/测试结果/{SN}）。
        /// </summary>
        string? ResolveRunDirectory(ModuleRunLayoutContext context) => null;
    }

    /// <summary>模块自定义运行目录布局上下文。</summary>
    public sealed record ModuleRunLayoutContext(
        string RootPath,
        string ArchiveName,
        string SerialNumber,
        string StationNumber,
        DateTime RecordTime);

    /// <summary>模块汇总中的单次测试记录。</summary>
    public sealed record ModuleSummaryRecord(
        string ArchiveName,
        string SerialNumber,
        string StationNumber,
        DateTime RecordTime,
        PersistencePayload? Payload,
        bool OverallOk,
        double RunTimeSeconds = 0);

    /// <summary>
    /// 模块汇总生成上下文：实时存盘传本次记录并追加已有汇总文件；
    /// Zip 导出传本批次全部记录并从空文件生成。
    /// </summary>
    public sealed record ModuleSummaryContext(
        string RootPath,
        IReadOnlyList<ModuleSummaryRecord> Records,
        bool AppendExisting);

    /// <summary>
    /// 模块存盘文件生成上下文（实时存盘 → 模块自定义存盘内容）。
    /// </summary>
    public sealed record ModuleSaveContext(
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

    /// <summary>
    /// 模块导出文件生成上下文（历史记录 → 模块自定义 zip 内容）。
    /// </summary>
    public sealed record ModuleExportContext(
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
