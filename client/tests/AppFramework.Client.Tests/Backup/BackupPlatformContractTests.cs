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
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;

namespace AppFramework.Client.Tests.Backup;

/// <summary>
/// M7 备份上传/历史/下载改接平台备份模块的契约护栏：
/// <list type="bullet">
/// <item>上传只打 <c>POST /api/v1/client/backups</c>，带 <c>device-backups-{channel}</c> 命名空间（一渠道一空间）、已注册安装实例 id、当前分支与载荷哈希；</item>
/// <item>安装实例未注册直接失败（平台拒绝无安装实例客户端上传），不产生请求；</item>
/// <item>列表按 <c>pageSize=200</c> 翻页拼回完整列表，可按安装实例/类型过滤，未知类型条目丢弃；</item>
/// <item>平台条目投影回旧门面：Kind 枚举、Channel→Branch、下载地址重算为客户端端点（忽略管理端 URL）；</item>
/// <item>下载按 <c>X-Content-Sha256</c> 校验，缺失时退化用 <c>ETag</c>，不匹配删文件。</item>
/// </list>
/// 手法：隔离 ConfigManager（当前分支取默认值）+ 桩 <see cref="HttpMessageHandler"/> 回平台信封，不依赖真实服务端。
/// </summary>
[Collection("ConfigManagerFacade")]
public sealed class BackupPlatformContractTests : IDisposable
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid NodeId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _baseDir =
        Path.Combine(Path.GetTempPath(), "appfw-backup", Guid.NewGuid().ToString("N"));

    private readonly StubBackupServer _server = new();
    private readonly StubGateway _gateway = new();
    private readonly HttpClient _http;
    private readonly BackupClient _client;
    private readonly ConfigManager _config;

    public BackupPlatformContractTests()
    {
        Directory.CreateDirectory(_baseDir);
        _config = new ConfigManager(new ConfigOptions { BaseDirectory = _baseDir, EnableFileWatcher = false });
        ConfigManager.SetProvider(_config);

        _http = new HttpClient(_server);
        _client = new BackupClient(_gateway, _http);
    }

    [Fact]
    public async Task Upload_PostsPlatformRequest_AndMapsLegacyDto()
    {
        Guid backupId = Guid.NewGuid();
        _server.UploadData = BackupPayload(backupId, "config", _gateway.ServerInstallationId, name: "config_pc_20261116");
        const string payload = "{\"files\":{\"appsettings.json\":\"{}\"}}";

        BackupUploadResult result = await _client.UploadAsync(BackupPayloadKind.Config, "config_pc_20261116", payload);

        Assert.True(result.Success);
        BackupDto dto = Assert.IsType<BackupDto>(result.Backup);
        Assert.Equal(backupId, dto.Id);
        Assert.Equal(_gateway.ServerInstallationId, dto.InstallationId);
        Assert.Equal(BackupPayloadKind.Config, dto.Kind);
        Assert.Equal("config_pc_20261116", dto.Name);
        Assert.Equal("stable", dto.Branch);
        Assert.Equal("测试设备", dto.NodeName);
        Assert.Equal("deadbeef", dto.Sha256);
        Assert.Equal(4096, dto.SizeBytes);
        Assert.True(dto.HasInline);
        Assert.False(dto.HasFile);
        Assert.Equal($"/api/v1/client/backups/{backupId:D}/download", dto.DownloadUrl);

        RequestSnapshot request = Assert.Single(_server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/api/v1/client/backups", request.Path);
        Assert.Equal("Bearer m2m-test-token", request.Authorization);

        using JsonDocument body = JsonDocument.Parse(request.Body!);
        JsonElement root = body.RootElement;
        Assert.Equal(
            PlatformBackupContractAdapter.DeviceNamespaceKey(VersionBranchSettings.DefaultBranchName),
            root.GetProperty("namespaceKey").GetString());
        Assert.Equal("config", root.GetProperty("kind").GetString());
        Assert.Equal("config_pc_20261116", root.GetProperty("name").GetString());
        Assert.Equal(_gateway.ServerInstallationId!.Value.ToString("D"), root.GetProperty("installationId").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("moduleId").ValueKind);
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(AppInfoStore.Current.Version, root.GetProperty("frameworkVersion").GetString());
        Assert.Equal(VersionBranchSettings.DefaultBranchName, root.GetProperty("channel").GetString());
        Assert.Equal(payload, root.GetProperty("payloadJson").GetString());
        Assert.Equal(Sha(Encoding.UTF8.GetBytes(payload)), root.GetProperty("sha256").GetString());
    }

    [Fact]
    public async Task Upload_WithoutRegisteredDevice_FailsWithoutRequest()
    {
        _gateway.InstallationId = null;

        BackupUploadResult result = await _client.UploadAsync(BackupPayloadKind.Config, "config", "{}");

        Assert.False(result.Success);
        Assert.Contains("尚未在服务端注册", result.ErrorMessage);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Upload_NonSuccessStatus_SurfacesEnvelopeMessage()
    {
        _server.FailureMessage = "命名空间渠道为 default，不接受 torque 渠道的备份。";
        _server.FailureStatus = HttpStatusCode.Conflict;
        _server.FailureCode = 40901;

        BackupUploadResult result = await _client.UploadAsync(BackupPayloadKind.Config, "config", "{}");

        Assert.False(result.Success);
        Assert.Contains("409", result.ErrorMessage);
        Assert.Contains("code=40901", result.ErrorMessage);
        Assert.Contains("命名空间渠道为 default", result.ErrorMessage);
    }

    [Fact]
    public async Task Upload_NonDefaultBranch_UsesChannelNamespace()
    {
        _config.Set(new VersionBranchSettings { CurrentBranch = "torque" });
        _server.UploadData = BackupPayload(
            Guid.NewGuid(), "config", _gateway.ServerInstallationId, channel: "torque");

        BackupUploadResult result = await _client.UploadAsync(BackupPayloadKind.Config, "config", "{}");

        Assert.True(result.Success);
        using JsonDocument body = JsonDocument.Parse(Assert.Single(_server.Requests).Body!);
        Assert.Equal("device-backups-torque", body.RootElement.GetProperty("namespaceKey").GetString());
        Assert.Equal("torque", body.RootElement.GetProperty("channel").GetString());

        _server.Requests.Clear();
        _server.Total = 1;
        await _client.ListAsync(BackupPayloadKind.Config);
        Assert.Contains("namespaceKey=device-backups-torque", Assert.Single(_server.Requests).Query);
    }

    [Fact]
    public async Task List_AllVisible_PagesThroughEnvelope_AndFiltersUnknownKind()
    {
        _server.Total = 250;

        IReadOnlyList<BackupDto> items = await _client.ListAllVisibleAsync(BackupPayloadKind.Profile);

        Assert.Equal(250, items.Count);
        Assert.Equal(2, _server.Requests.Count);
        Assert.All(_server.Requests, request =>
        {
            Assert.Equal("/api/v1/client/backups", request.Path);
            Assert.Contains("pageSize=200", request.Query);
            Assert.Contains("namespaceKey=device-backups-default", request.Query);
            Assert.Contains("kind=profile", request.Query);
            Assert.DoesNotContain("installationId=", request.Query);
            Assert.Equal("Bearer m2m-test-token", request.Authorization);
        });
        Assert.Contains("page=1", _server.Requests[0].Query);
        Assert.Contains("page=2", _server.Requests[1].Query);

        BackupDto first = items[0];
        Assert.Equal(BackupPayloadKind.Profile, first.Kind);
        Assert.Equal("stable", first.Branch);
        Assert.Equal($"/api/v1/client/backups/{first.Id:D}/download", first.DownloadUrl);
    }

    [Fact]
    public async Task List_ForInstallation_PassesInstallationIdAndKind()
    {
        _server.Total = 1;

        IReadOnlyList<BackupDto> items = await _client.ListAsync(BackupPayloadKind.Config);

        Assert.Single(items);
        RequestSnapshot request = Assert.Single(_server.Requests);
        Assert.Contains($"installationId={_gateway.ServerInstallationId!.Value:D}", request.Query);
        Assert.Contains("namespaceKey=device-backups-default", request.Query);
        Assert.Contains("kind=config", request.Query);
    }

    [Fact]
    public async Task List_UnknownKindItems_AreDropped()
    {
        _server.Total = 2;
        _server.ItemsOverride =
        [
            BackupPayload(Guid.NewGuid(), kind: "snapshot"),
            BackupPayload(Guid.NewGuid(), kind: "config"),
        ];

        IReadOnlyList<BackupDto> items = await _client.ListAllVisibleAsync(null);

        BackupDto single = Assert.Single(items);
        Assert.Equal(BackupPayloadKind.Config, single.Kind);
    }

    [Fact]
    public async Task List_FailureEnvelope_ReturnsEmpty()
    {
        _server.FailureMessage = "无权限";

        IReadOnlyList<BackupDto> items = await _client.ListAllVisibleAsync(null);

        Assert.Empty(items);
    }

    [Fact]
    public async Task List_Offline_DoesNotSendRequest()
    {
        _gateway.RestBaseUri = null;

        IReadOnlyList<BackupDto> items = await _client.ListAllVisibleAsync(null);

        Assert.Empty(items);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Download_VerifiesContentShaHeader_AndWritesPayload()
    {
        Guid backupId = Guid.NewGuid();
        byte[] content = Encoding.UTF8.GetBytes("{\"files\":{}}");
        _server.AddBackup(backupId, content, shaHeader: Sha(content));
        string directory = Path.Combine(_baseDir, "download-ok");

        BackupDownloadResult result = await _client.DownloadAsync(
            PlatformBackupContractAdapter.DownloadUrl(backupId), directory);

        Assert.True(result.Verified);
        Assert.NotNull(result.FilePath);
        Assert.Equal(Sha(content), result.ActualSha256);
        Assert.Equal(content.Length, result.SizeBytes);
        Assert.Equal("{\"files\":{}}", await File.ReadAllTextAsync(result.FilePath));
        Assert.Equal($"/api/v1/client/backups/{backupId:D}/download", Assert.Single(_server.Requests).Path);
    }

    [Fact]
    public async Task Download_FallsBackToETag_WhenShaHeaderMissing()
    {
        Guid backupId = Guid.NewGuid();
        byte[] content = Encoding.UTF8.GetBytes("large-payload");
        _server.AddBackup(backupId, content, shaHeader: string.Empty, etag: Sha(content));
        string directory = Path.Combine(_baseDir, "download-etag");

        BackupDownloadResult result = await _client.DownloadAsync(
            PlatformBackupContractAdapter.DownloadUrl(backupId), directory);

        Assert.True(result.Verified);
        Assert.Equal(Sha(content), result.ActualSha256);
    }

    [Fact]
    public async Task Download_HashMismatch_DeletesFile()
    {
        Guid backupId = Guid.NewGuid();
        _server.AddBackup(backupId, Encoding.UTF8.GetBytes("tampered"), shaHeader: "deadbeef");
        string directory = Path.Combine(_baseDir, "download-mismatch");

        BackupDownloadResult result = await _client.DownloadAsync(
            PlatformBackupContractAdapter.DownloadUrl(backupId), directory);

        Assert.False(result.Verified);
        Assert.Null(result.FilePath);
        Assert.Contains("完整性校验失败", result.ErrorMessage);
        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task Download_NonSuccessStatus_SurfacesHttpStatus()
    {
        string directory = Path.Combine(_baseDir, "download-missing");

        BackupDownloadResult result = await _client.DownloadAsync(
            PlatformBackupContractAdapter.DownloadUrl(Guid.NewGuid()), directory);

        Assert.False(result.Verified);
        Assert.Null(result.FilePath);
        Assert.Contains("404", result.ErrorMessage);
        Assert.Empty(Directory.GetFiles(directory));
    }

    private static object BackupPayload(
        Guid id,
        string kind,
        Guid? installationId = null,
        string channel = "stable",
        bool hasInline = true,
        bool hasFile = false,
        string? fileName = null,
        string? name = null) =>
        new
        {
            id,
            namespaceKey = "device-backups",
            kind,
            name = name ?? $"backup_{id:N}"[..16],
            installationId,
            nodeId = NodeId,
            nodeName = "测试设备",
            moduleId = (string?)null,
            schemaVersion = 1,
            frameworkVersion = "1.0.0.400",
            channel,
            sizeBytes = 4096L,
            sha256 = "deadbeef",
            hasInline,
            hasFile,
            fileName,
            downloadUrl = $"/api/v1/admin/backups/{id:D}/download",
            createdAt = CreatedAt,
            createdBy = "tester",
        };

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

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

    /// <summary>备份客户端所需网关面：REST 基址、M2M 令牌、安装实例身份。</summary>
    private sealed class StubGateway : IServerGateway
    {
        public Uri? RestBaseUri { get; set; } = new("http://127.0.0.1:9");

        public string? Token { get; set; } = "m2m-test-token";

        public Guid? InstallationId { get; set; } = Guid.Parse("11111111-2222-3333-4444-555555555555");

        public ServerConnectionState State => ServerConnectionState.Online;

        public bool IsOnline => true;

        public DeviceOnlineStatus StationStatus { get; set; } = DeviceOnlineStatus.Online;

        public Guid? ServerInstallationId => InstallationId;

        public Guid? ServerNodeId => NodeId;

        public PermissionManifestStatus PermissionManifestStatus =>
            AppFramework.Communication.Server.PermissionManifestStatus.Unknown;

        public int? PermissionManifestErrorCode => null;

        public string DeviceName => "测试设备";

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

    /// <summary>桩平台备份端点：列表分页、上传信封、下载流与哈希头。</summary>
    private sealed class StubBackupServer : HttpMessageHandler
    {
        private readonly Dictionary<Guid, Backup> _backups = [];

        public object? UploadData { get; set; }

        public long Total { get; set; }

        public IReadOnlyList<object>? ItemsOverride { get; set; }

        public string? FailureMessage { get; set; }

        /// <summary>失败响应的 HTTP 状态；默认为 200（信封内 isSuccess=false）。</summary>
        public HttpStatusCode FailureStatus { get; set; } = HttpStatusCode.OK;

        /// <summary>失败信封里的业务代码。</summary>
        public int FailureCode { get; set; } = 40000;

        public List<RequestSnapshot> Requests { get; } = [];

        public void AddBackup(Guid id, byte[] content, string shaHeader, string? etag = null) =>
            _backups[id] = new Backup(content, shaHeader, etag);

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
            if (path == "/api/v1/client/backups" && request.Method == HttpMethod.Post)
            {
                return FailureMessage is not null
                    ? Envelope(FailureStatus, false, FailureMessage, null, FailureCode)
                    : Envelope(HttpStatusCode.OK, true, null, UploadData);
            }

            if (path == "/api/v1/client/backups" && request.Method == HttpMethod.Get)
            {
                if (FailureMessage is not null)
                {
                    return Envelope(FailureStatus, false, FailureMessage, null, FailureCode);
                }

                int page = QueryInt(request.RequestUri, "page", 1);
                int pageSize = QueryInt(request.RequestUri, "pageSize", 20);
                List<object> all;
                if (ItemsOverride is not null)
                {
                    all = [.. ItemsOverride];
                }
                else
                {
                    string kind = KindFromQuery(request.RequestUri);
                    all = [.. Enumerable.Range(0, (int)Total).Select(_ => BackupPayload(Guid.NewGuid(), kind))];
                }

                List<object> items = [.. all.Skip((page - 1) * pageSize).Take(pageSize)];
                return Envelope(
                    HttpStatusCode.OK,
                    true,
                    null,
                    new { items, page, pageSize, total = ItemsOverride?.Count ?? Total, nextCursor = (string?)null });
            }

            if (path.StartsWith("/api/v1/client/backups/", StringComparison.Ordinal)
                && path.EndsWith("/download", StringComparison.Ordinal)
                && TryBackupId(path, out Guid backupId)
                && _backups.TryGetValue(backupId, out Backup? backup))
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(backup.Content),
                };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                response.Headers.TryAddWithoutValidation("X-Content-Sha256", backup.ShaHeader);
                if (backup.ETag is { Length: > 0 } etag)
                {
                    response.Headers.ETag = new EntityTagHeaderValue($"\"{etag}\"");
                }
                return response;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static int QueryInt(Uri uri, string name, int fallback)
        {
            string query = uri.Query;
            foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int index = pair.IndexOf('=', StringComparison.Ordinal);
                if (index > 0 && pair[..index].Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return int.TryParse(pair[(index + 1)..], out int value) ? value : fallback;
                }
            }

            return fallback;
        }

        private static string KindFromQuery(Uri uri) =>
            uri.Query.Contains("kind=profile", StringComparison.OrdinalIgnoreCase) ? "profile" : "config";

        private static bool TryBackupId(string path, out Guid id)
        {
            const string Prefix = "/api/v1/client/backups/";
            string segment = path[Prefix.Length..];
            int slash = segment.IndexOf('/');
            return Guid.TryParse(slash < 0 ? segment : segment[..slash], out id);
        }

        private static HttpResponseMessage Envelope(
            HttpStatusCode status,
            bool success,
            string? message,
            object? data,
            int failureCode = 40000) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        isSuccess = success,
                        code = success ? 0 : failureCode,
                        message,
                        data,
                        traceId = (string?)null,
                    }, Json),
                    Encoding.UTF8,
                    "application/json"),
            };

        private sealed record Backup(byte[] Content, string ShaHeader, string? ETag);
    }
}
