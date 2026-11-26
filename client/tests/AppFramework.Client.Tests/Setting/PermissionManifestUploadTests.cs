using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Platform.Client;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// M2.1 权限清单上报状态机护栏：未锁→一次 PUT；已锁→零请求；610 不重试；5xx 下轮再试；
/// 401/403/404 分类；路径转义、camelCase body、清单不含平台身份码。
/// 手法与 <see cref="ServerGatewayM2MTests"/> 一致：真实网关 + 假 HTTP Handler，不连真实服务端。
/// </summary>
[Collection("ConfigManagerFacade")]
public sealed class PermissionManifestUploadTests : IDisposable
{
    private readonly string _baseDir =
        Path.Combine(Path.GetTempPath(), "appfw-manifest", Guid.NewGuid().ToString("N"));

    private readonly StubTokenHandler _tokenHandler = new();
    private readonly StubManifestHandler _manifestHandler = new();

    private HttpClient? _platformHttp;
    private HttpClient? _manifestHttp;
    private ConfigManager? _config;
    private ServerGateway? _gateway;

    [Fact]
    public async Task Unlocked_UploadsExactlyOnce_AndMarksLocked()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();

        string? first = await gateway.GetAccessTokenAsync();
        string? second = await gateway.GetAccessTokenAsync();

        Assert.Equal("m2m-token-1", first);
        Assert.Equal(first, second);
        Assert.Single(_tokenHandler.Requests);
        Assert.Single(_manifestHandler.Requests);
        Assert.Equal(PermissionManifestStatus.Locked, gateway.PermissionManifestStatus);
        Assert.Null(gateway.PermissionManifestErrorCode);

        HttpRequestMessage request = _manifestHandler.Requests[0];
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("/api/v1/apps/appframework/permissions", request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("m2m-token-1", request.Headers.Authorization.Parameter);
    }

    [Fact]
    public async Task AdminUnlock_ReportsAgainOnNextTokenRefresh()
    {
        UseSettings(EnabledSettings());
        _tokenHandler.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30);
        ServerGateway gateway = CreateGateway();

        await gateway.GetAccessTokenAsync();
        Assert.Equal(PermissionManifestStatus.Locked, gateway.PermissionManifestStatus);
        Assert.Single(_manifestHandler.Requests);

        // 管理台解锁：下一次令牌响应回到未锁，本进程应重报一次并重新锁定。
        _tokenHandler.PermissionsLocked = false;
        await gateway.GetAccessTokenAsync();

        Assert.Equal(2, _manifestHandler.Requests.Count);
        Assert.Equal(PermissionManifestStatus.Locked, gateway.PermissionManifestStatus);
    }

    [Fact]
    public async Task LockedToken_UploadsNothing()
    {
        UseSettings(EnabledSettings());
        _tokenHandler.PermissionsLocked = true;
        ServerGateway gateway = CreateGateway();

        Assert.NotNull(await gateway.GetAccessTokenAsync());

        Assert.Empty(_manifestHandler.Requests);
        Assert.Equal(PermissionManifestStatus.Locked, gateway.PermissionManifestStatus);
    }

    [Fact]
    public async Task AlreadyLocked612_IsTreatedAsLocked_WithoutError()
    {
        UseSettings(EnabledSettings());
        _manifestHandler.Responder = _ => StubManifestHandler.Envelope(612, success: false, locked: null);
        ServerGateway gateway = CreateGateway();

        Assert.NotNull(await gateway.GetAccessTokenAsync());

        Assert.Single(_manifestHandler.Requests);
        Assert.Equal(PermissionManifestStatus.Locked, gateway.PermissionManifestStatus);
        Assert.Null(gateway.PermissionManifestErrorCode);
    }

    [Fact]
    public async Task InvalidManifest610_DoesNotRetryWithinProcess()
    {
        UseSettings(EnabledSettings());
        _manifestHandler.Responder = _ => StubManifestHandler.Envelope(610, success: false, locked: null);
        _tokenHandler.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30);
        ServerGateway gateway = CreateGateway();

        await gateway.GetAccessTokenAsync();
        await gateway.GetAccessTokenAsync();

        Assert.Equal(2, _tokenHandler.Requests.Count);
        Assert.Single(_manifestHandler.Requests);
        Assert.Equal(PermissionManifestStatus.UploadFailed, gateway.PermissionManifestStatus);
        Assert.Equal(610, gateway.PermissionManifestErrorCode);
    }

    [Fact]
    public async Task Transient5xx_RetriesOnNextTokenRefresh()
    {
        UseSettings(EnabledSettings());
        _manifestHandler.Responder = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        _tokenHandler.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30);
        ServerGateway gateway = CreateGateway();

        await gateway.GetAccessTokenAsync();
        Assert.Equal(PermissionManifestStatus.UploadFailed, gateway.PermissionManifestStatus);
        Assert.Equal(503, gateway.PermissionManifestErrorCode);

        _manifestHandler.Responder = _ => StubManifestHandler.Envelope(0, success: true, locked: true);
        await gateway.GetAccessTokenAsync();

        Assert.Equal(2, _manifestHandler.Requests.Count);
        Assert.Equal(PermissionManifestStatus.Locked, gateway.PermissionManifestStatus);
        Assert.Null(gateway.PermissionManifestErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 401)]
    [InlineData(HttpStatusCode.Forbidden, 403)]
    [InlineData(HttpStatusCode.NotFound, 404)]
    public async Task CredentialAndConfigFailures_AreClassifiedAndNotRetried(
        HttpStatusCode status,
        int expectedCode)
    {
        UseSettings(EnabledSettings());
        _manifestHandler.Responder = _ => new HttpResponseMessage(status);
        _tokenHandler.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30);
        ServerGateway gateway = CreateGateway();

        await gateway.GetAccessTokenAsync();
        await gateway.GetAccessTokenAsync();

        Assert.Single(_manifestHandler.Requests);
        Assert.Equal(PermissionManifestStatus.UploadFailed, gateway.PermissionManifestStatus);
        Assert.Equal(expectedCode, gateway.PermissionManifestErrorCode);
    }

    [Fact]
    public async Task Request_EscapesAppKey_AndSendsCamelCaseManifestWithoutPlatformCodes()
    {
        UseSettings(new ServerConnectionSettings
        {
            Enabled = true,
            AppKey = "app framework/key",
            ApiKey = "pk-device-001",
        });
        ServerGateway gateway = CreateGateway();

        await gateway.GetAccessTokenAsync();

        HttpRequestMessage request = Assert.Single(_manifestHandler.Requests);
        Assert.Equal("/api/v1/apps/app%20framework%2Fkey/permissions", request.RequestUri!.AbsolutePath);

        string body = Assert.Single(_manifestHandler.Bodies);
        Assert.Contains("\"displayName\"", body);
        Assert.Contains("\"groupLabel\"", body);
        Assert.Contains("\"presets\":[", body);
        Assert.Contains("\"key\":\"admin\"", body);
        Assert.Contains("\"key\":\"engineer\"", body);
        Assert.Contains("\"key\":\"operator\"", body);
        Assert.DoesNotContain("\"DisplayName\"", body);
        Assert.DoesNotContain("identity.", body);
        Assert.Equal(30, CountOccurrences(body, "\"code\":\"client."));
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static ServerConnectionSettings EnabledSettings() => new()
    {
        Enabled = true,
        AppKey = "appframework",
        ApiKey = "pk-device-001",
    };

    private void UseSettings(ServerConnectionSettings settings)
    {
        Directory.CreateDirectory(_baseDir);
        _config = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _baseDir,
            EnableFileWatcher = false,
        });
        _config.SetAsync(settings).GetAwaiter().GetResult();
        ConfigManager.SetProvider(_config);
    }

    private ServerGateway CreateGateway()
    {
        _platformHttp = new HttpClient(_tokenHandler);
        _manifestHttp = new HttpClient(_manifestHandler);
        _gateway = new ServerGateway(
            new DeviceIdentityProvider(),
            options => new PlatformClient(
                new PlatformClientOptions { BaseUrl = options.BaseUri!.GetLeftPart(UriPartial.Authority) },
                _platformHttp),
            new ClientPermissionManifestClient(_manifestHttp));
        return _gateway;
    }

    public void Dispose()
    {
        _gateway?.Dispose();
        ConfigManager.SetProvider(null);
        _config?.Dispose();
        _platformHttp?.Dispose();
        _manifestHttp?.Dispose();

        try
        {
            if (Directory.Exists(_baseDir))
            {
                Directory.Delete(_baseDir, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理尽力而为
        }
    }

    private sealed class StubTokenHandler : HttpMessageHandler
    {
        private int _issued;

        public List<HttpRequestMessage> Requests { get; } = [];

        public bool PermissionsLocked { get; set; }

        public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(1);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            string accessToken = $"m2m-token-{Interlocked.Increment(ref _issued)}";
            var envelope = new
            {
                isSuccess = true,
                code = 0,
                message = (string?)null,
                data = new
                {
                    accessToken,
                    tokenType = "Bearer",
                    expiresAt = ExpiresAt,
                    appKey = "appframework",
                    scopes = new[] { "backup.read" },
                    permissionsLocked = PermissionsLocked,
                },
                traceId = (string?)null,
            };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class StubManifestHandler : HttpMessageHandler
    {
        private int _calls;

        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        public Func<int, HttpResponseMessage> Responder { get; set; } =
            _ => Envelope(0, success: true, locked: true);

        public static HttpResponseMessage Envelope(int code, bool success, bool? locked, string? message = null)
        {
            object? data = locked is null
                ? null
                : new { permissions = Array.Empty<object>(), presets = Array.Empty<object>(), locked = locked.Value };
            var envelope = new
            {
                isSuccess = success,
                code,
                message,
                data,
                traceId = (string?)null,
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json"),
            };
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));
            return Responder(Interlocked.Increment(ref _calls));
        }
    }
}
