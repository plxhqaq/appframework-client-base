using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Module
{
    /// <summary>
    /// 模块专属的文件内容提供者。
    /// 模块实现此接口以自定义特定类别的文件输出。
    /// </summary>
    public interface IModuleFileContentProvider
    {
        /// <summary>内容类别标识</summary>
        PersistenceContentKind Kind { get; }

        /// <summary>
        /// 生成文件内容。框架负责写入磁盘，模块只负责产出字节/文本。
        /// </summary>
        IReadOnlyList<FileContentItem> GenerateContent(ModuleFileContentContext context);
    }

    /// <summary>文件内容条目</summary>
    public sealed record FileContentItem(
        string RelativePath,
        byte[] Content
    );

    /// <summary>
    /// 模块文件内容生成的上下文。
    /// AppFramework.Module 已引用 AppFramework.Service 与 AppFramework.Data.Processing，
    /// 此处直接使用具体类型以保持编译期安全。
    /// </summary>
    public sealed record ModuleFileContentContext(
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
