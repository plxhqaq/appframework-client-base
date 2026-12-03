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
    }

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
