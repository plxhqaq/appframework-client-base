using AppFramework.Server.Shared.Enums;

namespace AppFramework.Server.Shared.Contracts;

/// <summary>
/// 备份清单项（历史列表，不含载荷正文）。迁移 M8：从旧 <c>AppFramework.Server.Shared</c>
/// 收敛到客户端兼容层，仅保留平台端点适配实际使用的字段。
/// </summary>
public sealed record BackupDto(
    Guid Id,
    Guid? InstallationId,
    BackupPayloadKind Kind,
    string Name,
    string? ModuleId,
    int SchemaVersion,
    string FrameworkVersion,
    string? Branch,
    long SizeBytes,
    string? Sha256,
    /// <summary>是否以文件存储（大载荷）；true 时走 downloadUrl。</summary>
    bool HasFile,
    /// <summary>相对下载地址（客户端适配器按安装实例端点重新拼装）。</summary>
    string? DownloadUrl,
    /// <summary>是否有内联载荷（小载荷详情可读）。</summary>
    bool HasInline,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    /// <summary>上传时的原始文件名（含扩展名）；仅文件型备份有，内联为 null，供下载还原。</summary>
    string? FileName,
    /// <summary>所属物理节点 id。</summary>
    Guid? NodeId = null,
    /// <summary>归属节点展示名（创建时快照，供按节点辨认）。</summary>
    string? NodeName = null);
