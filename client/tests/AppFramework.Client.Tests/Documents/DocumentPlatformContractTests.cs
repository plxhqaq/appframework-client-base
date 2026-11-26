using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;
using AppFramework.Service.Documents;

namespace AppFramework.Client.Tests.Documents;

/// <summary>
/// M4 文档同步改接平台文档模块的护栏：端点从 <c>/api/client/documents</c> 换到
/// <c>/api/v1/client/documents</c>，信封换成平台 <c>ApiResult&lt;ClientDocumentManifest&gt;</c>，
/// 清单条目投影回旧门面 <see cref="DocumentManifestDto"/>（分类固定 ClientUsage、ContentHash 取 Sha256）。
///
/// 手法：ConfigManager 用目录隔离的真实实例顶替静态门面，平台侧用桩 <see cref="HttpMessageHandler"/>
/// 回平台信封与流式下载——验证请求形状、映射、哈希校验与“清单失败不删本地副本”，不依赖真实服务端。
/// </summary>
[Collection("ConfigManagerFacade")]
public sealed class DocumentPlatformContractTests : IDisposable
{
    private static readonly DateTimeOffset UpdatedAt = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly string _baseDir =
        Path.Combine(Path.GetTempPath(), "appfw-documents", Guid.NewGuid().ToString("N"));

    private readonly StubDocumentServer _server = new();
    private readonly StubGateway _gateway = new();
    private readonly HttpClient _http;
    private readonly DocumentClient _client;
    private readonly ConfigManager _config;
    private readonly DocumentSyncService _service;

    public DocumentPlatformContractTests()
    {
        Directory.CreateDirectory(_baseDir);
        _config = new ConfigManager(new ConfigOptions { BaseDirectory = _baseDir, EnableFileWatcher = false });
        ConfigManager.SetProvider(_config);

        _http = new HttpClient(_server);
        _client = new DocumentClient(_gateway, _http);
        _service = new DocumentSyncService(_client);
    }

    [Fact]
    public async Task Manifest_MapsPlatformEnvelope_ToLegacyFacade()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        _server.Add(first, "使用手册", "1.2.0", "manual.md", Bytes("hello"));
        _server.Add(second, "快速入门", null, "quick.bin", Bytes("world"));

        DocumentManifestResult result = await _client.GetManifestAsync();

        Assert.True(result.Success);
        Assert.Equal(2, result.Items.Count);
        DocumentManifestDto manual = Assert.Single(result.Items, d => d.DocumentId == first);
        Assert.Equal(DocumentCategory.ClientUsage, manual.Category);
        Assert.Equal("使用手册", manual.Title);
        Assert.Equal("1.2.0", manual.ApplicableVersion);
        Assert.Equal(UpdatedAt, manual.UpdatedAt);
        Assert.Equal(5, manual.SizeBytes);
        Assert.Equal(_server.ShaOf(first), manual.ContentHash);

        Assert.Equal("/api/v1/client/documents/manifest", Assert.Single(_server.RequestPaths));
        Assert.Equal("Bearer m2m-test-token", Assert.Single(_server.Authorizations));
    }

    [Fact]
    public async Task Manifest_Empty_IsSuccessWithNoItems()
    {
        _server.EmptyManifest = true;

        DocumentManifestResult result = await _client.GetManifestAsync();

        Assert.True(result.Success);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Manifest_FailureEnvelope_DoesNotBecomeEmptySuccess()
    {
        _server.FailureMessage = "无权访问文档清单";

        DocumentManifestResult result = await _client.GetManifestAsync();

        Assert.False(result.Success);
        Assert.Contains("无权访问文档清单", result.ErrorMessage);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Manifest_HttpFailure_ReportsError()
    {
        _server.ManifestStatusCode = HttpStatusCode.Forbidden;

        DocumentManifestResult result = await _client.GetManifestAsync();

        Assert.False(result.Success);
        Assert.Contains("403", result.ErrorMessage);
    }

    [Fact]
    public async Task Manifest_Offline_WhenGatewayHasNoBaseUri()
    {
        _gateway.RestBaseUri = null;

        DocumentManifestResult result = await _client.GetManifestAsync();

        Assert.False(result.Success);
        Assert.Equal("服务器未连接。", result.ErrorMessage);
        Assert.Empty(_server.RequestPaths);
    }

    [Fact]
    public async Task Manifest_MissingToken_FailsWithoutRequest()
    {
        _gateway.Token = null;

        DocumentManifestResult result = await _client.GetManifestAsync();

        Assert.False(result.Success);
        Assert.Contains("访问令牌", result.ErrorMessage);
        Assert.Empty(_server.RequestPaths);
    }

    [Fact]
    public async Task Download_UsesPlatformPath_VerifiesManifestHash_AndKeepsOriginalName()
    {
        Guid id = Guid.NewGuid();
        _server.Add(id, "使用手册", null, "使用手册.md", Bytes("download-body"));
        string directory = Path.Combine(_baseDir, "download");

        DocumentFileResult result = await _client.DownloadFileAsync(id, directory, _server.ShaOf(id));

        Assert.True(result.Verified);
        Assert.NotNull(result.TempFilePath);
        Assert.True(File.Exists(result.TempFilePath));
        Assert.Equal("使用手册.md", result.OriginalFileName);
        Assert.Equal(_server.ShaOf(id), result.ActualSha256);
        Assert.Equal(13, result.SizeBytes);
        Assert.Equal($"/api/v1/client/documents/{id:N}/download", Assert.Single(_server.RequestPaths));
        Assert.Empty(Directory.GetFiles(directory, "*.pending"));
    }

    [Fact]
    public async Task Download_FallsBackToEtag_WhenNoExpectedHash()
    {
        Guid id = Guid.NewGuid();
        _server.Add(id, "手册", null, "manual.txt", Bytes("etag-body"));
        string directory = Path.Combine(_baseDir, "download-etag");

        DocumentFileResult result = await _client.DownloadFileAsync(id, directory);

        Assert.True(result.Verified);
        Assert.Equal(_server.ShaOf(id), result.ExpectedSha256);
        Assert.NotNull(result.TempFilePath);
    }

    [Fact]
    public async Task Download_HashMismatch_DeletesPendingFile()
    {
        Guid id = Guid.NewGuid();
        _server.Add(id, "手册", null, "manual.bin", Bytes("mismatch-body"));
        string directory = Path.Combine(_baseDir, "download-mismatch");

        DocumentFileResult result = await _client.DownloadFileAsync(id, directory, "deadbeef");

        Assert.False(result.Verified);
        Assert.Null(result.TempFilePath);
        Assert.Contains("完整性校验失败", result.ErrorMessage);
        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task Sync_DownloadsThenSkips_AndPrunesWhenManifestEmpties()
    {
        Guid id = Guid.NewGuid();
        _server.Add(id, "使用手册", "1.0.0", "manual.md", Bytes("sync-body"));

        DocSyncOutcome first = await _service.SyncAsync();
        Assert.True(first.Success);
        Assert.Equal(1, first.Summary.Downloaded);
        LocalDocEntry entry = Assert.Single(_service.GetLocalDocs(), e => e.DocumentId == id);
        Assert.True(File.Exists(_service.ResolveLocalPath(entry)));

        DocSyncOutcome second = await _service.SyncAsync();
        Assert.True(second.Success);
        Assert.Equal(1, second.Summary.Skipped);
        Assert.Equal(0, second.Summary.Removed);

        _server.EmptyManifest = true;
        DocSyncOutcome third = await _service.SyncAsync();
        Assert.True(third.Success);
        Assert.Equal(1, third.Summary.Removed);
        Assert.DoesNotContain(_service.GetLocalDocs(), e => e.DocumentId == id);
        Assert.False(File.Exists(_service.ResolveLocalPath(entry)));
    }

    [Fact]
    public async Task Sync_ManifestFailure_KeepsExistingLocalCopy()
    {
        Guid id = Guid.NewGuid();
        _server.Add(id, "使用手册", null, "manual.md", Bytes("keep-me"));
        DocSyncOutcome first = await _service.SyncAsync();
        Assert.True(first.Success);
        LocalDocEntry entry = Assert.Single(_service.GetLocalDocs(), e => e.DocumentId == id);

        _server.FailureMessage = "平台暂不可用";
        DocSyncOutcome failed = await _service.SyncAsync();

        Assert.False(failed.Success);
        Assert.Contains("平台暂不可用", failed.ErrorMessage);
        Assert.Equal(0, failed.Summary.Removed);
        Assert.Contains(_service.GetLocalDocs(), e => e.DocumentId == id);
        Assert.True(File.Exists(_service.ResolveLocalPath(entry)));
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    public void Dispose()
    {
        _service.Dispose();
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

    /// <summary>只提供文档同步所需两面的网关桩：REST 基地址与 M2M 令牌。</summary>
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

    /// <summary>桩平台文档端点：按登记的文档回清单/下载，并记录请求形状。</summary>
    private sealed class StubDocumentServer : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly List<Document> _documents = [];

        public bool EmptyManifest { get; set; }

        public string? FailureMessage { get; set; }

        public HttpStatusCode? ManifestStatusCode { get; set; }

        public List<string> RequestPaths { get; } = [];

        public List<string?> Authorizations { get; } = [];

        public void Add(Guid id, string title, string? applicableVersion, string fileName, byte[] bytes) =>
            _documents.Add(new Document(id, title, applicableVersion, fileName, bytes,
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()));

        public string ShaOf(Guid id) => _documents.Single(d => d.Id == id).Sha256;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestPaths.Add(request.RequestUri!.AbsolutePath);
            Authorizations.Add(request.Headers.Authorization?.ToString());

            string path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("/manifest", StringComparison.Ordinal))
            {
                return Task.FromResult(ManifestResponse());
            }

            int index = path.LastIndexOf('/');
            if (index > 0 && path.EndsWith("/download", StringComparison.Ordinal)
                && Guid.TryParseExact(path[(index - 32)..index], "N", out Guid id))
            {
                return Task.FromResult(DownloadResponse(id));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private HttpResponseMessage ManifestResponse()
        {
            if (ManifestStatusCode is { } status)
            {
                return new HttpResponseMessage(status)
                {
                    Content = new StringContent(Envelope(false, "清单接口拒绝访问", null), Encoding.UTF8, "application/json"),
                };
            }

            if (FailureMessage is not null)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Envelope(false, FailureMessage, null), Encoding.UTF8, "application/json"),
                };
            }

            var data = new
            {
                items = EmptyManifest
                    ? []
                    : _documents.Select(d => new
                    {
                        documentId = d.Id,
                        collectionKey = "default",
                        title = d.Title,
                        applicableVersion = d.ApplicableVersion,
                        revision = 1,
                        fileName = d.FileName,
                        contentType = "application/octet-stream",
                        sizeBytes = d.Bytes.Length,
                        sha256 = d.Sha256,
                        updatedAt = UpdatedAt,
                        downloadUrl = $"/api/v1/client/documents/{d.Id:N}/download",
                    }).ToArray(),
                generatedAt = UpdatedAt,
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Envelope(true, null, data), Encoding.UTF8, "application/json"),
            };
        }

        private HttpResponseMessage DownloadResponse(Guid id)
        {
            Document? document = _documents.SingleOrDefault(d => d.Id == id);
            if (document is null)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var content = new ByteArrayContent(document.Bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = document.FileName,
            };
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            response.Headers.ETag = new EntityTagHeaderValue($"\"{document.Sha256}\"");
            return response;
        }

        private static string Envelope(bool success, string? message, object? data) =>
            JsonSerializer.Serialize(new
            {
                isSuccess = success,
                code = success ? 0 : 40300,
                message,
                data,
                traceId = (string?)null,
            }, Json);

        private sealed record Document(
            Guid Id,
            string Title,
            string? ApplicableVersion,
            string FileName,
            byte[] Bytes,
            string Sha256);
    }
}
