using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppFramework.Communication.Server;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;

namespace AppFramework.Client.Tests.Update;

/// <summary>
/// M5 检查更新/增量/更新器改接平台版本模块的护栏：
/// <list type="bullet">
/// <item>检查更新只打平台 <c>POST /api/v1/client/versions/check</c>，请求带渠道键 + win-x64 + 更新器版本；</item>
/// <item>平台一次响应投影成旧整包/增量两个门面，下载地址按平台 GUID 端点拼装；</item>
/// <item>清单走平台 <c>/{channel}/{version}/manifest</c> 并映射回旧 <see cref="UpdateManifestDto"/>；</item>
/// <item>安装包/更新器包走平台包端点（X-Content-Sha256 + Content-Disposition），增量文件按 sha256 内容寻址下载。</item>
/// </list>
/// 手法：隔离 ConfigManager（当前分支取默认渠道键）+ 桩 <see cref="HttpMessageHandler"/> 回平台信封与流式体，
/// 不依赖真实服务端与已发布产物。
/// </summary>
[Collection("ConfigManagerFacade")]
public sealed class UpdatePlatformContractTests : IDisposable
{
    private static readonly DateTimeOffset PublishedAt = new(2026, 11, 10, 9, 30, 0, TimeSpan.Zero);

    private readonly string _baseDir =
        Path.Combine(Path.GetTempPath(), "appfw-update", Guid.NewGuid().ToString("N"));

    private readonly StubVersionServer _server = new();
    private readonly StubGateway _gateway = new();
    private readonly HttpClient _http;
    private readonly UpdateClient _client;
    private readonly ConfigManager _config;

    public UpdatePlatformContractTests()
    {
        Directory.CreateDirectory(_baseDir);
        _config = new ConfigManager(new ConfigOptions { BaseDirectory = _baseDir, EnableFileWatcher = false });
        ConfigManager.SetProvider(_config);

        _http = new HttpClient(_server);
        _client = new UpdateClient(_gateway, _http);
    }

    [Fact]
    public async Task CheckUpdate_PostsPlatformRequest_AndMapsLegacyFacade()
    {
        Guid packageId = Guid.NewGuid();
        _server.CheckData = CheckPayload(
            hasUpdate: true,
            latestVersion: "1.0.0.400",
            channelKey: "stable",
            installer: PackagePayload(packageId),
            notes: "修复若干问题");

        UpdateCheckOutcome outcome = await _client.CheckUpdateAsync();

        Assert.Equal(UpdateCheckState.UpdateAvailable, outcome.State);
        CheckUpdateResponse response = Assert.IsType<CheckUpdateResponse>(outcome.Response);
        Assert.True(response.HasUpdate);
        Assert.Equal("1.0.0.400", response.LatestVersion);
        Assert.Equal("stable", response.LatestBranch);
        Assert.Equal("修复若干问题", response.ReleaseNotes);
        Assert.Equal(PublishedAt, response.ReleaseTime);
        Assert.Equal($"/api/v1/client/versions/packages/{packageId}/download", response.InstallerDownloadUrl);

        RequestSnapshot check = Assert.Single(_server.Requests, r => r.Path == "/api/v1/client/versions/check");
        Assert.Equal("POST", check.Method);
        Assert.Equal("Bearer m2m-test-token", check.Authorization);
        using JsonDocument body = JsonDocument.Parse(check.Body!);
        Assert.Equal(AppBranchIdentity.Current, body.RootElement.GetProperty("channelKey").GetString());
        Assert.Equal(AppInfoStore.Current.Version, body.RootElement.GetProperty("currentVersion").GetString());
        Assert.Equal(
            ServerClientOptions.CurrentRuntimeIdentifier,
            body.RootElement.GetProperty("runtimeIdentifier").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("updaterVersion").ValueKind);
    }

    [Fact]
    public async Task CheckUpdate_UsesCurrentRuntimeIdentifier_ForRequestAndManifest()
    {
        // 运行时标识不再读配置：即使旧配置写了别的 RID，也以当前进程实际 RID 为准。
        await _config.SetAsync(new ServerConnectionSettings { RuntimeIdentifier = "win-arm64" });
        string rid = ServerClientOptions.CurrentRuntimeIdentifier;
        _server.CheckData = CheckPayload(
            hasUpdate: true,
            latestVersion: "1.0.0.400",
            channelKey: "stable",
            release: ReleasePayload("stable", "1.0.0.400", ("AppFramework.dll", "aa11", 1024L)));

        await _client.CheckUpdateAsync();

        RequestSnapshot check = Assert.Single(_server.Requests, r => r.Path == "/api/v1/client/versions/check");
        using JsonDocument body = JsonDocument.Parse(check.Body!);
        Assert.Equal(rid, body.RootElement.GetProperty("runtimeIdentifier").GetString());

        IncrementalCheckOutcome incremental = await _client.CheckUpdateIncrementalAsync("1.0.0.300");

        Assert.Equal(
            $"/api/v1/client/versions/stable/1.0.0.400/manifest?runtimeIdentifier={rid}",
            incremental.Response!.ManifestUrl);
    }

    [Fact]
    public async Task CheckUpdate_NoUpdate_IsUpToDateWithoutDownloadUrl()
    {
        _server.CheckData = CheckPayload(hasUpdate: false, latestVersion: AppInfoStore.Current.Version, channelKey: "stable");

        UpdateCheckOutcome outcome = await _client.CheckUpdateAsync();

        Assert.Equal(UpdateCheckState.UpToDate, outcome.State);
        Assert.False(outcome.HasUpdate);
        Assert.Null(outcome.Response!.InstallerDownloadUrl);
    }

    [Fact]
    public async Task CheckUpdate_FailureEnvelope_ReportsFailure()
    {
        _server.FailureMessage = "渠道不存在";

        UpdateCheckOutcome outcome = await _client.CheckUpdateAsync();

        Assert.Equal(UpdateCheckState.Failed, outcome.State);
        Assert.Contains("渠道不存在", outcome.ErrorMessage);
    }

    [Fact]
    public async Task CheckUpdate_ChannelNotFound_ReportsActionableFailure()
    {
        // 平台 404 + 业务码 200（VersionsChannelNotFound）：不能只报 HTTP 404，要提示渠道/产品身份不匹配
        _server.CheckStatus = HttpStatusCode.NotFound;
        _server.FailureCode = 200;
        _server.FailureMessage = "渠道 torque 不存在。";

        UpdateCheckOutcome outcome = await _client.CheckUpdateAsync();
        Assert.Equal(UpdateCheckState.Failed, outcome.State);
        Assert.Contains("服务端不存在", outcome.ErrorMessage);

        IncrementalCheckOutcome incremental = await _client.CheckUpdateIncrementalAsync("1.0.0.300");
        Assert.Equal(UpdateCheckState.Failed, incremental.State);
        Assert.Contains("服务端不存在", incremental.ErrorMessage);
    }

    [Fact]
    public async Task CheckUpdate_NoPublishedRelease_TreatedAsUpToDate()
    {
        // 平台 404 + 业务码 212（VersionsNoPublishedRelease）是首次部署的正常状态，按“已是最新”处理
        _server.CheckStatus = HttpStatusCode.NotFound;
        _server.FailureCode = 212;
        _server.FailureMessage = "渠道 stable 没有已发布版本。";

        UpdateCheckOutcome outcome = await _client.CheckUpdateAsync();
        Assert.Equal(UpdateCheckState.UpToDate, outcome.State);
        Assert.False(outcome.HasUpdate);

        IncrementalCheckOutcome incremental = await _client.CheckUpdateIncrementalAsync("1.0.0.300");
        Assert.Equal(UpdateCheckState.UpToDate, incremental.State);
        Assert.False(incremental.HasAnything);
        Assert.Null(incremental.ErrorMessage);
        Assert.Equal(AppBranchIdentity.Current, incremental.Response!.LatestBranch);
    }

    [Fact]
    public async Task CheckUpdate_Offline_DoesNotSendRequest()
    {
        _gateway.RestBaseUri = null;

        UpdateCheckOutcome outcome = await _client.CheckUpdateAsync();

        Assert.Equal(UpdateCheckState.Offline, outcome.State);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task IncrementalCheck_MapsUpdaterManifestAndSha256Template()
    {
        Guid packageId = Guid.NewGuid();
        Guid updaterId = Guid.NewGuid();
        _server.CheckData = CheckPayload(
            hasUpdate: true,
            latestVersion: "1.0.0.400",
            channelKey: "stable",
            installer: PackagePayload(packageId),
            updater: UpdaterPayload(updaterId),
            hasUpdaterUpdate: true,
            release: ReleasePayload("stable", "1.0.0.400", ("AppFramework.dll", "aa11", 1024L)));

        IncrementalCheckOutcome outcome = await _client.CheckUpdateIncrementalAsync("1.0.0.300");

        Assert.Equal(UpdateCheckState.UpdateAvailable, outcome.State);
        CheckUpdateIncrementalResponse response = Assert.IsType<CheckUpdateIncrementalResponse>(outcome.Response);
        Assert.True(outcome.HasAnything);
        Assert.True(response.HasUpdate);
        Assert.True(response.HasUpdaterUpdate);
        Assert.Equal("1.0.0.400", response.LatestVersion);
        Assert.Equal("stable", response.LatestBranch);
        Assert.Equal("/api/v1/client/versions/stable/1.0.0.400/manifest?runtimeIdentifier=win-x64", response.ManifestUrl);
        Assert.Equal("/api/v1/client/versions/download/{sha256}", response.FileUrlTemplate);
        Assert.Equal($"/api/v1/client/versions/packages/{packageId}/download", response.FallbackInstallerUrl);

        UpdaterInfoDto updater = Assert.IsType<UpdaterInfoDto>(response.Updater);
        Assert.Equal("1.0.0.300", updater.Version);
        Assert.Equal($"/api/v1/client/versions/updaters/{updaterId}/download", updater.DownloadUrl);
        Assert.Equal(128, updater.SizeBytes);

        RequestSnapshot check = Assert.Single(_server.Requests, r => r.Path == "/api/v1/client/versions/check");
        using JsonDocument body = JsonDocument.Parse(check.Body!);
        Assert.Equal("1.0.0.300", body.RootElement.GetProperty("updaterVersion").GetString());
    }

    [Fact]
    public async Task IncrementalCheck_UpdaterOnly_OffersNoAppDownload()
    {
        _server.CheckData = CheckPayload(
            hasUpdate: false,
            latestVersion: AppInfoStore.Current.Version,
            channelKey: "stable",
            updater: UpdaterPayload(Guid.NewGuid()),
            hasUpdaterUpdate: true);

        IncrementalCheckOutcome outcome = await _client.CheckUpdateIncrementalAsync("1.0.0.300");

        CheckUpdateIncrementalResponse response = outcome.Response!;
        Assert.True(response.HasUpdaterUpdate);
        Assert.False(response.HasUpdate);
        Assert.Null(response.ManifestUrl);
        Assert.Null(response.FileUrlTemplate);
        Assert.Null(response.FallbackInstallerUrl);
        Assert.True(outcome.HasAnything);
    }

    [Fact]
    public async Task IncrementalCheck_ReleaseWithoutFiles_DoesNotAdvertiseManifest()
    {
        Guid packageId = Guid.NewGuid();
        _server.CheckData = CheckPayload(
            hasUpdate: true,
            latestVersion: "1.0.0.400",
            channelKey: "stable",
            installer: PackagePayload(packageId),
            release: ReleasePayload("stable", "1.0.0.400"));

        IncrementalCheckOutcome outcome = await _client.CheckUpdateIncrementalAsync(null);

        CheckUpdateIncrementalResponse response = outcome.Response!;
        Assert.True(response.HasUpdate);
        Assert.Null(response.ManifestUrl);
        Assert.Null(response.FileUrlTemplate);
        Assert.Equal($"/api/v1/client/versions/packages/{packageId}/download", response.FallbackInstallerUrl);
    }

    [Fact]
    public async Task Manifest_UsesPlatformEndpoint_AndMapsLegacyEntries()
    {
        _server.ManifestData = ReleasePayload(
            "stable", "1.0.0.400",
            ("AppFramework.dll", "aa11", 1024L),
            ("modules/Test.dll", "bb22", 2048L));

        UpdateManifestDto? manifest = await _client.DownloadManifestAsync(
            "/api/v1/client/versions/stable/1.0.0.400/manifest?runtimeIdentifier=win-x64");

        Assert.NotNull(manifest);
        Assert.Equal(1, manifest.SchemaVersion);
        Assert.Equal("stable", manifest.Branch);
        Assert.Equal("1.0.0.400", manifest.Version);
        Assert.Null(manifest.GitCommit);
        Assert.Equal(PublishedAt, manifest.GeneratedAt);
        Assert.Collection(
            manifest.Entries,
            e =>
            {
                Assert.Equal("AppFramework.dll", e.Path);
                Assert.Equal("aa11", e.Sha256);
                Assert.Equal(1024, e.Size);
            },
            e =>
            {
                Assert.Equal("modules/Test.dll", e.Path);
                Assert.Equal("bb22", e.Sha256);
                Assert.Equal(2048, e.Size);
            });

        RequestSnapshot request = Assert.Single(_server.Requests);
        Assert.Equal("/api/v1/client/versions/stable/1.0.0.400/manifest", request.Path);
        Assert.Equal("?runtimeIdentifier=win-x64", request.Query);
        Assert.Equal("Bearer m2m-test-token", request.Authorization);
    }

    [Fact]
    public async Task Manifest_FailureEnvelope_ReturnsNull()
    {
        _server.FailureMessage = "清单未发布";

        UpdateManifestDto? manifest = await _client.DownloadManifestAsync(
            "/api/v1/client/versions/stable/1.0.0.400/manifest?runtimeIdentifier=win-x64");

        Assert.Null(manifest);
    }

    [Fact]
    public async Task Installer_DownloadsPlatformPackage_VerifiesHeaderHash_AndKeepsFileName()
    {
        Guid packageId = Guid.NewGuid();
        _server.AddPackage(packageId, Bytes("installer-binary"), "AppFramework-1.0.0.400.exe");
        string directory = Path.Combine(_baseDir, "installer");

        InstallerDownloadResult result = await _client.DownloadInstallerAsync(
            $"/api/v1/client/versions/packages/{packageId}/download", directory);

        Assert.True(result.Verified);
        Assert.NotNull(result.FilePath);
        Assert.True(File.Exists(result.FilePath));
        Assert.Equal("AppFramework-1.0.0.400.exe", Path.GetFileName(result.FilePath));
        Assert.Equal(_server.ShaOf(packageId), result.ExpectedSha256);
        Assert.Equal(_server.ShaOf(packageId), result.ActualSha256);
        Assert.Equal(16, result.SizeBytes);
        Assert.Equal($"/api/v1/client/versions/packages/{packageId}/download", Assert.Single(_server.Requests).Path);
    }

    [Fact]
    public async Task Installer_HashMismatch_DeletesDownloadedFile()
    {
        Guid packageId = Guid.NewGuid();
        _server.AddPackage(packageId, Bytes("tampered"), "AppFramework.exe", shaHeaderOverride: "deadbeef");
        string directory = Path.Combine(_baseDir, "installer-mismatch");

        InstallerDownloadResult result = await _client.DownloadInstallerAsync(
            $"/api/v1/client/versions/packages/{packageId}/download", directory);

        Assert.False(result.Verified);
        Assert.Null(result.FilePath);
        Assert.Contains("完整性校验失败", result.ErrorMessage);
        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task UpdateFiles_DownloadsBySha256_ThenSkipsViaResumeState()
    {
        byte[] first = Bytes("first-file");
        byte[] second = Bytes("second-file");
        string firstSha = Sha(first);
        string secondSha = Sha(second);
        _server.AddContent(firstSha, first);
        _server.AddContent(secondSha, second);

        UpdateManifestEntry[] entries =
        [
            new("AppFramework.dll", firstSha, first.Length),
            new("modules/Test.dll", secondSha, second.Length),
        ];
        string stagedDir = Path.Combine(_baseDir, "stage");

        UpdateFilesDownloadResult result = await _client.DownloadUpdateFilesAsync(
            entries, "/api/v1/client/versions/download/{sha256}", stagedDir);

        Assert.True(result.Success);
        Assert.Equal(2, result.DownloadedCount);
        Assert.Equal(2, result.TotalCount);
        Assert.Equal("first-file", File.ReadAllText(Path.Combine(stagedDir, "AppFramework.dll")));
        Assert.Equal("second-file", File.ReadAllText(Path.Combine(stagedDir, "modules", "Test.dll")));
        Assert.True(File.Exists(Path.Combine(stagedDir, "resume-state.json")));
        string[] paths = [.. _server.Requests.Select(r => r.Path)];
        Assert.Contains($"/api/v1/client/versions/download/{firstSha}", paths);
        Assert.Contains($"/api/v1/client/versions/download/{secondSha}", paths);

        int requestsAfterFirstRun = _server.Requests.Count;
        UpdateFilesDownloadResult secondRun = await _client.DownloadUpdateFilesAsync(
            entries, "/api/v1/client/versions/download/{sha256}", stagedDir);

        Assert.True(secondRun.Success);
        Assert.Equal(2, secondRun.DownloadedCount);
        Assert.Equal(requestsAfterFirstRun, _server.Requests.Count);
    }

    [Fact]
    public async Task UpdateFiles_HashMismatch_FailsAndKeepsNoFile()
    {
        byte[] content = Bytes("wrong-content");
        _server.AddContent("deadbeef", content);
        UpdateManifestEntry[] entries = [new("AppFramework.dll", "deadbeef", content.Length)];
        string stagedDir = Path.Combine(_baseDir, "stage-mismatch");

        UpdateFilesDownloadResult result = await _client.DownloadUpdateFilesAsync(
            entries, "/api/v1/client/versions/download/{sha256}", stagedDir);

        Assert.False(result.Success);
        Assert.Contains("完整性校验", result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(stagedDir, "AppFramework.dll")));
        Assert.Equal(3, _server.Requests.Count);
    }

    [Fact]
    public async Task Updater_DownloadsZip_VerifiesHash_AndExtractsFlatFiles()
    {
        Guid updaterId = Guid.NewGuid();
        byte[] zip = CreateZip(
            ("AppFramework.Updater.exe", "updater-binary"),
            ("app/Updater.Common.dll", "common-lib"));
        _server.AddUpdater(updaterId, zip, "AppFramework.Updater.zip");
        string updaterDir = Path.Combine(_baseDir, "updater");

        ResumeDownloadResult result = await _client.DownloadUpdaterAsync(
            $"/api/v1/client/versions/updaters/{updaterId}/download", updaterDir, _server.ShaOf(updaterId));

        Assert.True(result.Success);
        Assert.Equal("updater-binary", File.ReadAllText(Path.Combine(updaterDir, "AppFramework.Updater.exe")));
        Assert.Equal("common-lib", File.ReadAllText(Path.Combine(updaterDir, "Updater.Common.dll")));
        Assert.False(File.Exists(Path.Combine(updaterDir, "AppFramework.Updater.zip")));
        Assert.Equal($"/api/v1/client/versions/updaters/{updaterId}/download", Assert.Single(_server.Requests).Path);
    }

    private static object CheckPayload(
        bool hasUpdate,
        string latestVersion,
        string channelKey,
        object? installer = null,
        object? updater = null,
        bool hasUpdaterUpdate = false,
        object? release = null,
        string? notes = null) =>
        new
        {
            hasUpdate,
            channelKey,
            currentVersion = (string?)null,
            release,
            latestVersion,
            isDowngrade = false,
            hasUpdaterUpdate,
            updater,
            installer,
            incrementalPackage = (object?)null,
            notes,
            publishedAt = hasUpdate ? PublishedAt : (DateTimeOffset?)null,
        };

    private static object ReleasePayload(string channelKey, string version, params (string Path, string Sha256, long Size)[] files) =>
        new
        {
            releaseId = Guid.NewGuid(),
            channelKey,
            version,
            runtimeIdentifier = "win-x64",
            manifestHash = "manifest-hash",
            publishedAt = PublishedAt,
            files = files.Select(f => new { path = f.Path, sha256 = f.Sha256, sizeBytes = f.Size }).ToArray(),
        };

    private static object PackagePayload(Guid id) =>
        new
        {
            id,
            releaseId = Guid.NewGuid(),
            channelKey = "stable",
            version = "1.0.0.400",
            kind = "full",
            target = "app",
            format = "exe",
            fileName = "AppFramework-1.0.0.400.exe",
            sha256 = "package-sha",
            sizeBytes = 4096L,
            status = "published",
        };

    private static object UpdaterPayload(Guid id) =>
        new
        {
            id,
            target = "win-x64",
            version = "1.0.0.300",
            fileName = "AppFramework.Updater.zip",
            sha256 = "updater-sha",
            sizeBytes = 128L,
            manifestHash = (string?)null,
            status = "published",
            notes = (string?)null,
            publishedAt = PublishedAt,
        };

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] CreateZip(params (string Name, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string text) in files)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name);
                using Stream entryStream = entry.Open();
                byte[] data = Bytes(text);
                entryStream.Write(data, 0, data.Length);
            }
        }

        return stream.ToArray();
    }

    public void Dispose()
    {
        _http.Dispose();
        ConfigManager.SetProvider(null);
        _config.Dispose();

        try
        {
            if (Directory.Exists(_baseDir))
            {
                Directory.Delete(_baseDir, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理尽力而为，不影响用例结论
        }
    }

    /// <summary>请求快照：验证方法/路径/查询/鉴权与请求体形状。</summary>
    private sealed record RequestSnapshot(string Method, string Path, string Query, string? Authorization, string? Body);

    /// <summary>只提供更新客户端所需两面的网关桩：REST 基地址与 M2M 令牌。</summary>
    private sealed class StubGateway : IServerGateway
    {
        public Uri? RestBaseUri { get; set; } = new("http://127.0.0.1:9");

        public string? Token { get; set; } = "m2m-test-token";

        public ServerConnectionState State => ServerConnectionState.Online;

        public bool IsOnline => true;

        public DeviceOnlineStatus StationStatus { get; set; } = DeviceOnlineStatus.Online;

        public Guid? ServerInstallationId => null;

        public Guid? ServerNodeId => null;

        public PermissionManifestStatus PermissionManifestStatus =>
            AppFramework.Communication.Server.PermissionManifestStatus.Unknown;

        public int? PermissionManifestErrorCode => null;

        public string DeviceName => "test-device";

        public bool IsSingleLoginAvailable => false;

        public IObservable<ServerConnectionState> ObserveState() => throw new NotSupportedException();

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ReconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Token);

        public Task<SingleLoginSessionInfo?> SignInWithPasswordAsync(string userName, string password, CancellationToken cancellationToken = default) =>
            Task.FromResult<SingleLoginSessionInfo?>(null);

        public Task<SingleLoginSessionInfo?> RedeemSingleLoginKeyAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public event Action<ConfigPushCommand>? PushConfigReceived
        {
            add { }
            remove { }
        }

        public event Action<RestartCommand>? RestartReceived
        {
            add { }
            remove { }
        }

        public Task<string?> BeginQrLoginAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SingleLoginSessionInfo?> WaitForQrLoginAsync(string payload, int timeoutSeconds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CancelQrLoginAsync(string payload, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public event Action<LicenseChangedCommand>? LicenseChangedReceived
        {
            add { }
            remove { }
        }

        public event Action<InstallationDisabledCommand>? InstallationDisabledReceived;

        public event Action<NodeDisabledCommand>? NodeDisabledReceived;

        public event Action<UserSessionRevokedCommand>? UserSessionRevokedReceived;

        public event Action<ReleasePublishedCommand>? ReleasePublishedReceived;

        public event Action<DocumentChangedCommand>? DocumentChangedReceived;

        public event Action<PermissionManifestChangedCommand>? PermissionManifestChangedReceived;

        public Task ReportStationStateAsync(DeviceOnlineStatus status, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReportConfigPushAckAsync(ConfigPushAck ack, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>桩平台版本端点：按登记数据回检查/清单信封与包/内容下载，并记录请求形状。</summary>
    private sealed class StubVersionServer : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly Dictionary<string, byte[]> _contentBySha = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Guid, Package> _packages = [];
        private readonly Dictionary<Guid, Package> _updaters = [];

        public object? CheckData { get; set; }

        public object? ManifestData { get; set; }

        public string? FailureMessage { get; set; }

        /// <summary>检查端点失败时返回的 HTTP 状态（平台业务异常映射为 404/403 等）。</summary>
        public HttpStatusCode CheckStatus { get; set; } = HttpStatusCode.OK;

        /// <summary>检查端点失败时信封里的平台业务码（如 200 渠道不存在 / 212 无已发布版本）。</summary>
        public int? FailureCode { get; set; }

        public List<RequestSnapshot> Requests { get; } = [];

        public void AddContent(string sha256, byte[] bytes) => _contentBySha[sha256] = bytes;

        public void AddPackage(Guid id, byte[] bytes, string fileName, string? shaHeaderOverride = null) =>
            _packages[id] = new Package(bytes, fileName, shaHeaderOverride);

        public void AddUpdater(Guid id, byte[] bytes, string fileName) =>
            _updaters[id] = new Package(bytes, fileName, ShaHeaderOverride: null);

        public string ShaOf(Guid id) =>
            _packages.TryGetValue(id, out Package? package) ? Sha(package.Bytes) : Sha(_updaters[id].Bytes);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new RequestSnapshot(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.RequestUri.Query,
                request.Headers.Authorization?.ToString(),
                body));

            string path = request.RequestUri.AbsolutePath;
            if (path == "/api/v1/client/versions/check")
            {
                return FailureMessage is not null
                    ? Envelope(CheckStatus, false, FailureMessage, null, FailureCode)
                    : Envelope(HttpStatusCode.OK, true, null, CheckData);
            }

            if (path.EndsWith("/manifest", StringComparison.Ordinal))
            {
                return FailureMessage is not null
                    ? Envelope(HttpStatusCode.OK, false, FailureMessage, null)
                    : Envelope(HttpStatusCode.OK, true, null, ManifestData);
            }

            if (path.StartsWith("/api/v1/client/versions/packages/", StringComparison.Ordinal)
                && path.EndsWith("/download", StringComparison.Ordinal)
                && TryGuid(path, "/api/v1/client/versions/packages/", out Guid packageId)
                && _packages.TryGetValue(packageId, out Package? package))
            {
                return Download(package);
            }

            if (path.StartsWith("/api/v1/client/versions/updaters/", StringComparison.Ordinal)
                && path.EndsWith("/download", StringComparison.Ordinal)
                && TryGuid(path, "/api/v1/client/versions/updaters/", out Guid updaterId)
                && _updaters.TryGetValue(updaterId, out Package? updater))
            {
                return Download(updater);
            }

            const string ContentPrefix = "/api/v1/client/versions/download/";
            if (path.StartsWith(ContentPrefix, StringComparison.Ordinal)
                && _contentBySha.TryGetValue(path[ContentPrefix.Length..], out byte[]? content))
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(content),
                };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return response;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static bool TryGuid(string path, string prefix, out Guid id)
        {
            int end = path.IndexOf('/', prefix.Length);
            string segment = end < 0 ? path[prefix.Length..] : path[(prefix.Length)..end];
            return Guid.TryParse(segment, out id);
        }

        private static HttpResponseMessage Download(Package package)
        {
            var content = new ByteArrayContent(package.Bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = package.FileName,
            };

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            response.Headers.TryAddWithoutValidation(
                "X-Content-Sha256", package.ShaHeaderOverride ?? Sha(package.Bytes));
            return response;
        }

        private static HttpResponseMessage Envelope(
            HttpStatusCode status,
            bool success,
            string? message,
            object? data,
            int? failureCode = null) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        isSuccess = success,
                        code = success ? 0 : failureCode ?? 40000,
                        message,
                        data,
                        traceId = (string?)null,
                    }, Json),
                    Encoding.UTF8,
                    "application/json"),
            };

        private sealed record Package(byte[] Bytes, string FileName, string? ShaHeaderOverride);
    }
}
