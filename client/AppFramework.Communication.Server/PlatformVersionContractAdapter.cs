using AppFramework.Server.Shared.Contracts;
using PlatformReleaseManifest = Platform.Contracts.Versions.ReleaseManifestDto;
using PlatformVersionCheckRequest = Platform.Contracts.Versions.CheckUpdateRequest;
using PlatformVersionCheckResponse = Platform.Contracts.Versions.CheckUpdateResponse;

namespace AppFramework.Communication.Server;

/// <summary>
/// 平台版本契约 ↔ 旧更新门面的集中映射（迁移 M5）。
/// <para>
/// 平台一次 <c>POST /api/v1/client/versions/check</c> 返回本体清单、全量/增量包与更新器；
/// 旧 ViewModel/更新器契约仍按 <see cref="CheckUpdateResponse"/>、<see cref="CheckUpdateIncrementalResponse"/>、
/// <see cref="UpdateManifestDto"/> 工作，本类只做字段投影与端点拼装（下载地址全部相对平台基址）。
/// </para>
/// </summary>
internal static class PlatformVersionContractAdapter
{
    private const string ClientVersions = "/api/v1/client/versions";

    /// <summary>按内容哈希下载文件（平台内容寻址端点；无 X-Content-Sha256，由清单哈希校验）。</summary>
    public const string FileUrlTemplate = ClientVersions + "/download/{sha256}";

    /// <summary>检查更新请求：分支即平台渠道键，启用集合不再上报（平台按渠道键定位发布）。</summary>
    public static PlatformVersionCheckRequest ToCheckRequest(
        string channelKey, string currentVersion, string? updaterVersion, string? runtimeIdentifier = null) =>
        new(channelKey, currentVersion, ServerClientOptions.NormalizeRuntimeIdentifier(runtimeIdentifier), updaterVersion);

    /// <summary>平台检查结果 → 旧 <see cref="CheckUpdateResponse"/>（整包安装入口）。</summary>
    public static CheckUpdateResponse ToLegacyCheck(PlatformVersionCheckResponse response, string currentVersion) =>
        new(
            response.HasUpdate,
            response.LatestVersion ?? response.Release?.Version ?? currentVersion,
            response.ChannelKey,
            response.Notes,
            response.Installer is null ? null : PackageUrl(response.Installer.Id),
            response.PublishedAt);

    /// <summary>平台检查结果 → 旧增量门面：清单地址与按 sha256 下载模板在存在本体清单时给出。</summary>
    public static CheckUpdateIncrementalResponse ToLegacyIncremental(
        PlatformVersionCheckResponse response, string currentVersion, string? runtimeIdentifier = null)
    {
        PlatformReleaseManifest? release = response.Release;
        bool hasManifest = release is { Files.Count: > 0 };

        return new CheckUpdateIncrementalResponse(
            HasUpdaterUpdate: response.HasUpdaterUpdate,
            Updater: response.Updater is null
                ? null
                : new UpdaterInfoDto(
                    response.Updater.Version,
                    UpdaterUrl(response.Updater.Id),
                    response.Updater.Sha256,
                    response.Updater.SizeBytes),
            HasUpdate: response.HasUpdate,
            LatestVersion: response.LatestVersion ?? release?.Version ?? currentVersion,
            LatestBranch: response.ChannelKey,
            ManifestUrl: hasManifest ? ManifestUrl(release!.ChannelKey, release.Version, runtimeIdentifier) : null,
            FileUrlTemplate: hasManifest ? FileUrlTemplate : null,
            ReleaseNotes: response.Notes,
            ReleaseTime: response.PublishedAt,
            FallbackInstallerUrl: response.Installer is null ? null : PackageUrl(response.Installer.Id));
    }

    /// <summary>平台运行时清单 → 旧 <see cref="UpdateManifestDto"/>（平台无 GitCommit/生成时间，取发布时间）。</summary>
    public static UpdateManifestDto ToLegacyManifest(PlatformReleaseManifest manifest) =>
        new(
            1,
            manifest.ChannelKey,
            manifest.Version,
            null,
            manifest.PublishedAt ?? DateTimeOffset.UtcNow,
            [.. manifest.Files.Select(file => new UpdateManifestEntry(file.Path, file.Sha256, file.SizeBytes))]);

    /// <summary>本体运行时清单地址（渠道键/版本/运行时三元组定位已发布产物）。</summary>
    public static string ManifestUrl(string channelKey, string version, string? runtimeIdentifier = null) =>
        $"{ClientVersions}/{Uri.EscapeDataString(channelKey)}/{Uri.EscapeDataString(version)}/manifest?runtimeIdentifier={Uri.EscapeDataString(ServerClientOptions.NormalizeRuntimeIdentifier(runtimeIdentifier))}";

    /// <summary>全量/增量包下载地址（平台保留原文件名并回 X-Content-Sha256）。</summary>
    public static string PackageUrl(Guid packageId) => $"{ClientVersions}/packages/{packageId}/download";

    /// <summary>更新器分发包下载地址（平台保留原文件名并回 X-Content-Sha256）。</summary>
    public static string UpdaterUrl(Guid updaterId) => $"{ClientVersions}/updaters/{updaterId}/download";
}
