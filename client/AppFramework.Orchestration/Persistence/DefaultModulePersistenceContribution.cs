using AppFramework.Data.Processing.Models;
using AppFramework.Module;

namespace AppFramework.Orchestration.Persistence
{
    /// <summary>
    /// 默认持久化贡献实现。
    /// 为未声明 PersistenceContribution 的模块提供全量默认行为。
    /// 置于 Orchestration 层以避免 AppFramework.Service ↔ AppFramework.Module 循环引用。
    /// </summary>
    internal sealed class DefaultModulePersistenceContribution : IModulePersistenceContribution
    {
        public static readonly DefaultModulePersistenceContribution Instance = new();

        public IReadOnlySet<PersistenceContentKind> DeclaredContentKinds { get; }
            = new HashSet<PersistenceContentKind> { PersistenceContentKind.All };

        public IReadOnlyList<IModuleFileContentProvider> FileContentProviders { get; }
            = Array.Empty<IModuleFileContentProvider>();

        public IReadOnlyList<ExportColumnDescriptor> ExtraExportColumns { get; }
            = Array.Empty<ExportColumnDescriptor>();

        public IReadOnlyList<PreviewTabDescriptor> PreviewTabs { get; }
            = Array.Empty<PreviewTabDescriptor>();
    }
}
