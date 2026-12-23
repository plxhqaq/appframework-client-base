using AppFramework.Data.Processing.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 模块持久化信息（由上层从 IModulePersistenceContribution 转换而来）。
    /// 避免 Service 直接引用 Module 接口导致循环依赖。
    /// </summary>
    /// <param name="ContentKinds">模块声明的需要持久化的内容类别</param>
    /// <param name="FileContentProviders">
    /// 模块自定义文件内容提供者。
    /// 每项：(Kind, GenerateContent) —— GenerateContent 接受运行时上下文，返回 (RelativePath, Content) 列表。
    /// </param>
    /// <param name="ExportFileGenerator">
    /// 模块自定义 Zip 导出内容生成器：返回空表示使用框架默认导出。
    /// </param>
    /// <param name="SaveFileGenerator">
    /// 模块自定义存盘内容生成器：返回 null 表示使用框架默认存盘模板；
    /// 返回集合（可为空）则替代默认模板写入本次测试目录。
    /// </param>
    /// <param name="SummaryFileGenerator">
    /// 模块分层汇总生成器：实时存盘追加本次记录，Zip 导出按批次全量生成汇总文件。
    /// </param>
    public sealed record ModulePersistenceInfo(
        PersistenceContentKind ContentKinds,
        IReadOnlyList<(PersistenceContentKind Kind, Func<ModuleContentGenerationContext, IReadOnlyList<(string RelativePath, byte[] Content)>> GenerateContent)> FileContentProviders,
        Func<ModuleExportGenerationContext, IReadOnlyList<(string RelativePath, byte[] Content)>>? ExportFileGenerator = null,
        Func<ModuleSaveGenerationContext, IReadOnlyList<(string RelativePath, byte[] Content)>?>? SaveFileGenerator = null,
        Func<ModuleSummaryGenerationContext, IReadOnlyList<(string RelativePath, byte[] Content)>>? SummaryFileGenerator = null,
        Func<ModuleRunLayoutGenerationContext, string?>? RunDirectoryResolver = null
    );
}
