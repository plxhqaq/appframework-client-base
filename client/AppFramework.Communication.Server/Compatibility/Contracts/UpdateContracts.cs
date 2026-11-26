using AppFramework.Server.Shared.Enums;

namespace AppFramework.Server.Shared.Contracts;

/// <summary>检查更新结果（整包安装门面）。迁移 M8 收敛到客户端兼容层，字段与平台版本适配器输出一致。</summary>
public sealed record CheckUpdateResponse(
    bool HasUpdate,
    string LatestVersion,
    string LatestBranch,
    /// <summary>版本说明。</summary>
    string? ReleaseNotes,
    /// <summary>安装包下载相对路径（走 REST 下载）。</summary>
    string? InstallerDownloadUrl,
    DateTimeOffset? ReleaseTime);

/// <summary>增量更新检查结果（更新器/本体两条独立生命周期）。</summary>
public sealed record CheckUpdateIncrementalResponse(
    /// <summary>是否需要更新更新器（服务端最新更新器版本 &gt; 上报版本）。</summary>
    bool HasUpdaterUpdate,
    /// <summary>更新器下载信息（<see cref="HasUpdaterUpdate"/> 为真时非空）。</summary>
    UpdaterInfoDto? Updater,
    /// <summary>本体是否有可用更新。</summary>
    bool HasUpdate,
    /// <summary>本体最新版本号（无更新时为当前最新已知版本）。</summary>
    string LatestVersion,
    /// <summary>最新版本分支（供展示/裁剪）。</summary>
    string LatestBranch,
    /// <summary>本体清单下载地址（有增量包时非空）。</summary>
    string? ManifestUrl,
    /// <summary>按文件下载 URL 模板；为 null 表示无增量包（配合 <see cref="FallbackInstallerUrl"/> 走全量）。</summary>
    string? FileUrlTemplate,
    /// <summary>版本说明。</summary>
    string? ReleaseNotes,
    /// <summary>发布时间。</summary>
    DateTimeOffset? ReleaseTime,
    /// <summary>全量安装包下载相对地址（无增量包或需回退时非空）。</summary>
    string? FallbackInstallerUrl);

/// <summary>更新器下载信息（服务端登记的最新版本）。</summary>
public sealed record UpdaterInfoDto(
    string Version,
    /// <summary>更新器 exe 下载相对地址。</summary>
    string DownloadUrl,
    /// <summary>exe 内容 sha256（十六进制小写），客户端下载后校验。</summary>
    string Sha256,
    long SizeBytes);

/// <summary>全文件清单（服务端存、客户端按此计算差异）。</summary>
public sealed record UpdateManifestDto(
    /// <summary>清单格式版本（当前 1）。</summary>
    int SchemaVersion,
    string Branch,
    string Version,
    string? GitCommit,
    DateTimeOffset GeneratedAt,
    UpdateManifestEntry[] Entries);

/// <summary>清单单文件条目：相对路径 + sha256（小写 hex）+ 字节数。</summary>
public sealed record UpdateManifestEntry(string Path, string Sha256, long Size);

/// <summary>文档清单项（旧文档同步门面）。</summary>
public sealed record DocumentManifestDto(
    Guid DocumentId,
    DocumentCategory Category,
    string Title,
    /// <summary>适用客户端版本（仅 ClientUsage 有意义）。</summary>
    string? ApplicableVersion,
    DateTimeOffset UpdatedAt,
    long SizeBytes,
    /// <summary>内容哈希，用于客户端增量判断（是否需重新下载）。</summary>
    string ContentHash);
