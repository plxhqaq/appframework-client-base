using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using PlatformBackupConventions = global::Platform.Contracts.Backups.BackupConventions;
using PlatformBackupDto = global::Platform.Contracts.Backups.BackupDto;
using PlatformCreateBackupRequest = global::Platform.Contracts.Backups.CreateBackupRequest;
using PlatformPageQuery = global::Platform.Contracts.PageQuery;

namespace AppFramework.Communication.Server;

/// <summary>
/// 迁移 M7：平台备份契约 ↔ 旧备份门面的集中映射（纯函数）。
/// <para>
/// 平台客户端端点固定 <c>/api/v1/client/backups</c>：上传必须带已注册安装实例 id，类型用字符串
/// <c>config</c>/<c>profile</c>，渠道字段名是 <c>Channel</c>；列表返回 <c>PageResult</c>。
/// 旧 ViewModel/协调器仍按 <see cref="BackupDto"/>（<see cref="BackupPayloadKind"/> 枚举 + <c>Branch</c>）工作。
/// </para>
/// <para>
/// <b>下载地址必须重算</b>：平台 DTO 的 <c>DownloadUrl</c> 是管理端 <c>/api/v1/admin/...</c>，设备令牌无权访问；
/// 这里统一投影为客户端下载端点，恢复/下发都按它取载荷。
/// </para>
/// </summary>
internal static class PlatformBackupContractAdapter
{
    /// <summary>平台客户端备份端点（列表/上传）。</summary>
    public const string ClientBackupsPath = "/api/v1/client/backups";

    /// <summary>列表单页上限：与平台 <see cref="PlatformPageQuery.MaxPageSize"/> 对齐，尽量少翻页。</summary>
    public const int ListPageSize = PlatformPageQuery.MaxPageSize;

    /// <summary>客户端下载地址（平台内联载荷与文件载荷共用该端点）。</summary>
    public static string DownloadUrl(Guid backupId) => $"{ClientBackupsPath}/{backupId:D}/download";

    /// <summary>设备备份命名空间键（一渠道一空间）：与平台 <c>BackupConventions</c> 同一推导。</summary>
    public static string DeviceNamespaceKey(string? channel) =>
        PlatformBackupConventions.DeviceBackupsNamespaceKeyForChannel(channel);

    /// <summary>旧枚举 → 平台类型字符串。</summary>
    public static string ToPlatformKind(BackupPayloadKind kind) => kind switch
    {
        BackupPayloadKind.Config => PlatformBackupConventions.KindConfig,
        BackupPayloadKind.Profile => PlatformBackupConventions.KindProfile,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的备份类型。"),
    };

    /// <summary>平台类型字符串 → 旧枚举；未知类型返回 <c>false</c>（列表里应忽略而不是猜）。</summary>
    public static bool TryMapKind(string? kind, out BackupPayloadKind mapped)
    {
        switch (kind)
        {
            case PlatformBackupConventions.KindConfig:
                mapped = BackupPayloadKind.Config;
                return true;
            case PlatformBackupConventions.KindProfile:
                mapped = BackupPayloadKind.Profile;
                return true;
            default:
                mapped = default;
                return false;
        }
    }

    /// <summary>上传请求：归属取已注册安装实例 id，命名空间按当前分支映射 <c>device-backups-{channel}</c>，渠道写入当前分支。</summary>
    public static PlatformCreateBackupRequest ToUploadRequest(
        BackupPayloadKind kind,
        string name,
        Guid installationId,
        string? moduleId,
        int schemaVersion,
        string frameworkVersion,
        string? channel,
        string payloadJson,
        string sha256) =>
        new(
            NamespaceKey: DeviceNamespaceKey(channel),
            Kind: ToPlatformKind(kind),
            Name: name,
            InstallationId: installationId,
            ModuleId: moduleId,
            SchemaVersion: schemaVersion,
            FrameworkVersion: frameworkVersion,
            Channel: channel,
            PayloadJson: payloadJson,
            Sha256: sha256);

    /// <summary>平台条目 → 旧门面；未知类型返回 <c>null</c>。</summary>
    public static BackupDto? ToLegacyDto(PlatformBackupDto dto)
    {
        if (!TryMapKind(dto.Kind, out BackupPayloadKind kind))
        {
            return null;
        }

        return new BackupDto(
            dto.Id,
            dto.InstallationId,
            kind,
            dto.Name,
            dto.ModuleId,
            dto.SchemaVersion,
            dto.FrameworkVersion,
            dto.Channel,
            dto.SizeBytes,
            dto.Sha256,
            dto.HasFile,
            DownloadUrl(dto.Id),
            dto.HasInline,
            dto.CreatedAt,
            dto.CreatedBy,
            dto.FileName,
            dto.NodeId,
            dto.NodeName);
    }

    /// <summary>批量投影，过滤未知类型（服务端新增类型时旧端不展示也不恢复）。</summary>
    public static IReadOnlyList<BackupDto> ToLegacyDtos(IEnumerable<PlatformBackupDto> items)
    {
        var mapped = new List<BackupDto>();
        foreach (PlatformBackupDto item in items)
        {
            if (ToLegacyDto(item) is { } dto)
            {
                mapped.Add(dto);
            }
        }

        return mapped;
    }
}
