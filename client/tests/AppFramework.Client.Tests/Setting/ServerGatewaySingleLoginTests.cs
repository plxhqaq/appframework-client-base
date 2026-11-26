using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Platform.Client;
using AppFramework.Server.Shared.Enums;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// M2 单次密钥/扫码登录改平台 REST 的护栏：
/// 兑换与扫码都走平台匿名端点（<c>/api/v1/identity/singlekey/redeem</c>、<c>/api/v1/identity/qr/sessions</c>），
/// 临时会话只返回主体自述，且不得污染网关缓存的 M2M 令牌。平台侧用桩 <see cref="HttpMessageHandler"/> 回信封。
/// </summary>
[Collection("ConfigManagerFacade")]
public sealed class ServerGatewaySingleLoginTests : IDisposable
{
    private static readonly Guid TempUserId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30);

    private readonly string _baseDir =
        Path.Combine(Path.GetTempPath(), "appfw-singlelogin", Guid.NewGuid().ToString("N"));

    private readonly StubPlatformHandler _handler = new();
    private HttpClient? _platformHttp;
    private ConfigManager? _config;
    private ServerGateway? _gateway;

    [Fact]
    public void SingleLoginAvailability_FollowsRestConfiguration_NotHubState()
    {
        // 无 AppKey/ApiKey 时设备接入是 Disabled（Hub 永远不连），但单次密钥/扫码仍可用。
        UseSettings(new ServerConnectionSettings { Enabled = true });
        ServerGateway gateway = CreateGateway();

        Assert.Equal(ServerConnectionState.Disabled, gateway.State);
        Assert.True(gateway.IsSingleLoginAvailable);
    }

    [Fact]
    public void SingleLoginAvailability_False_WhenConnectionDisabled()
    {
        UseSettings(new ServerConnectionSettings { Enabled = false, AppKey = "appframework", ApiKey = "pk-device-001" });
        ServerGateway gateway = CreateGateway();

        Assert.False(gateway.IsSingleLoginAvailable);
    }

    [Fact]
    public async Task Redeem_ReturnsPlatformSession_AndKeepsM2MTokenCache()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        _handler.Respond = request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/apps/token" => TokenEnvelope("m2m-token-1"),
            "/api/v1/identity/singlekey/redeem" => SessionEnvelope(),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };

        string? m2m = await gateway.GetAccessTokenAsync();
        SingleLoginSessionInfo? session = await gateway.RedeemSingleLoginKeyAsync("123456");
        string? m2mAfterRedeem = await gateway.GetAccessTokenAsync();

        Assert.Equal("m2m-token-1", m2m);
        Assert.Equal("m2m-token-1", m2mAfterRedeem);
        Assert.Single(_handler.Requests, r => r.RequestUri!.AbsolutePath == "/api/v1/apps/token");

        Assert.NotNull(session);
        Assert.Equal(TempUserId, session.UserId);
        Assert.Equal("temp-user", session.UserName);
        Assert.Equal("临时用户", session.DisplayName);
        Assert.Equal(new[] { "engineer" }, session.RoleNames);
        Assert.Equal(new[] { "client.action.save", "identity.user.manage" }, session.Permissions);
        Assert.Equal(ExpiresAt.ToUnixTimeSeconds(), session.ExpiresAt.ToUnixTimeSeconds());

        HttpRequestMessage redeem = Assert.Single(_handler.Requests, r => r.RequestUri!.AbsolutePath == "/api/v1/identity/singlekey/redeem");
        Assert.Equal(HttpMethod.Post, redeem.Method);
        string body = _handler.Bodies[_handler.Requests.IndexOf(redeem)];
        Assert.Contains("\"key\":\"123456\"", body);
        Assert.Contains("\"deviceFingerprint\":", body);
        Assert.Contains("\"machineCode\":", body);
        Assert.Contains("\"installGuid\":", body);
    }

    [Fact]
    public async Task Redeem_ReturnsNull_WhenPlatformRejects()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        _handler.Respond = _ => ErrorEnvelope(HttpStatusCode.BadRequest, 40012, "单次密钥无效。");

        Assert.Null(await gateway.RedeemSingleLoginKeyAsync("000000"));
    }

    [Fact]
    public async Task Redeem_ReturnsNull_WhenConnectionDisabled()
    {
        UseSettings(new ServerConnectionSettings { Enabled = false });
        ServerGateway gateway = CreateGateway();

        Assert.Null(await gateway.RedeemSingleLoginKeyAsync("123456"));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task SignInWithPassword_ReturnsPlatformSession_AndKeepsM2MTokenCache()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        _handler.Respond = request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/apps/token" => TokenEnvelope("m2m-token-1"),
            "/api/v1/identity/login" => LoginEnvelope(),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };

        string? m2m = await gateway.GetAccessTokenAsync();
        SingleLoginSessionInfo? session = await gateway.SignInWithPasswordAsync("operator-1", "Pwd@12345");
        string? m2mAfterSignIn = await gateway.GetAccessTokenAsync();

        Assert.Equal("m2m-token-1", m2m);
        Assert.Equal("m2m-token-1", m2mAfterSignIn);
        Assert.Single(_handler.Requests, r => r.RequestUri!.AbsolutePath == "/api/v1/apps/token");

        Assert.NotNull(session);
        Assert.Equal(TempUserId, session.UserId);
        Assert.Equal("operator-1", session.UserName);
        Assert.Equal(new[] { "operator" }, session.RoleNames);
        Assert.Equal(new[] { "client.action.query" }, session.Permissions);

        HttpRequestMessage login = Assert.Single(_handler.Requests, r => r.RequestUri!.AbsolutePath == "/api/v1/identity/login");
        Assert.Equal(HttpMethod.Post, login.Method);
        string body = _handler.Bodies[_handler.Requests.IndexOf(login)];
        Assert.Contains("\"userName\":\"operator-1\"", body);
        Assert.Contains("\"appKey\":\"appframework\"", body);
        Assert.Contains("\"deviceFingerprint\":", body);
        Assert.Contains("\"machineCode\":", body);
        Assert.Contains("\"installGuid\":", body);
    }

    [Fact]
    public async Task SignInWithPassword_ReturnsNull_WhenCredentialsRejected()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        _handler.Respond = _ => ErrorEnvelope(HttpStatusCode.Unauthorized, 10002, "用户名或密码错误。");

        Assert.Null(await gateway.SignInWithPasswordAsync("operator-1", "wrong-password"));
    }

    [Fact]
    public async Task SignInWithPassword_ReturnsNull_WithoutRequest_WhenAppKeyMissing()
    {
        UseSettings(new ServerConnectionSettings { Enabled = true, ApiKey = "pk-device-001" });
        ServerGateway gateway = CreateGateway();

        Assert.Null(await gateway.SignInWithPasswordAsync("operator-1", "Pwd@12345"));
        Assert.Empty(_handler.Requests);
    }

    [Theory]
    [InlineData("https://ops.example.com:8444")]
    [InlineData("http://10.1.17.221:8081")]
    public async Task BeginQrLogin_ReturnsApprovalPayload(string origin)
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        Guid requestId = Guid.NewGuid();
        _handler.Respond = request =>
            request.RequestUri!.AbsolutePath == "/api/v1/identity/qr/sessions"
                ? Envelope(new
                {
                    requestId,
                    expiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
                    payload = $"{origin}/qr-login/{requestId:D}",
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound);

        string? payload = await gateway.BeginQrLoginAsync();

        Assert.Equal($"{origin}/qr-login/{requestId:D}", payload);
        HttpRequestMessage create = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, create.Method);
        string body = _handler.Bodies[_handler.Requests.IndexOf(create)];
        Assert.Contains("\"appKey\":\"appframework\"", body);
        Assert.Contains("\"machineCode\":", body);
        Assert.Contains("\"installGuid\":", body);
    }

    [Theory]
    [InlineData("https://ops.example.com:8444")]
    [InlineData("http://10.1.17.221:8081")]
    public async Task WaitForQrLogin_Approved_ReturnsPlatformSession(string origin)
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        Guid requestId = Guid.NewGuid();
        _handler.Respond = request =>
            request.RequestUri!.AbsolutePath == $"/api/v1/identity/qr/sessions/{requestId:D}"
                ? Envelope(new
                {
                    requestId,
                    status = "approved",
                    createdAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                    expiresAt = ExpiresAt,
                    approvedAt = DateTimeOffset.UtcNow,
                    session = new
                    {
                        accessToken = "temp-token",
                        expiresAt = ExpiresAt,
                        user = new
                        {
                            userId = TempUserId,
                            userName = "temp-user",
                            displayName = "临时用户",
                            roles = new[] { "engineer" },
                            permissions = new[] { "client.action.save" },
                            appKeys = Array.Empty<string>(),
                            mustChangePassword = false,
                            appKey = (string?)null,
                        },
                    },
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound);

        SingleLoginSessionInfo? session = await gateway.WaitForQrLoginAsync($"{origin}/qr-login/{requestId:D}", 5);

        Assert.NotNull(session);
        Assert.Equal(TempUserId, session.UserId);
        Assert.Equal("client.action.save", Assert.Single(session.Permissions));
        Assert.All(_handler.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task WaitForQrLogin_Rejected_ReturnsNull()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        Guid requestId = Guid.NewGuid();
        _handler.Respond = _ => Envelope(new
        {
            requestId,
            status = "rejected",
            createdAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            expiresAt = ExpiresAt,
            approvedAt = (DateTimeOffset?)null,
            session = (object?)null,
        });

        Assert.Null(await gateway.WaitForQrLoginAsync(requestId.ToString("D"), 5));
    }

    [Fact]
    public async Task WaitForQrLogin_InvalidPayload_ReturnsNull_WithoutRequest()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();

        Assert.Null(await gateway.WaitForQrLoginAsync("not-a-request-id", 5));
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task WaitForQrLogin_Timeout_ReturnsNull()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        Guid requestId = Guid.NewGuid();
        _handler.Respond = _ => Envelope(new
        {
            requestId,
            status = "pending",
            createdAt = DateTimeOffset.UtcNow,
            expiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            approvedAt = (DateTimeOffset?)null,
            session = (object?)null,
        });

        Assert.Null(await gateway.WaitForQrLoginAsync(requestId.ToString("D"), 1));
    }

    [Theory]
    [InlineData("https://ops.example.com:8444")]
    [InlineData("http://10.1.17.221:8081")]
    public async Task CancelQrLogin_PostsCancelForParsedRequestId(string origin)
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        Guid requestId = Guid.NewGuid();
        _handler.Respond = _ => Envelope(new
        {
            requestId,
            status = "cancelled",
            createdAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            expiresAt = ExpiresAt,
            approvedAt = (DateTimeOffset?)null,
            session = (object?)null,
        });

        await gateway.CancelQrLoginAsync($"{origin}/qr-login/{requestId:D}");

        HttpRequestMessage cancel = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, cancel.Method);
        Assert.Equal($"/api/v1/identity/qr/sessions/{requestId:D}/cancel", cancel.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task CancelQrLogin_InvalidPayload_NoRequest()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();

        await gateway.CancelQrLoginAsync("not-a-request-id");

        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task CancelQrLogin_SwallowsPlatformError()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();
        _handler.Respond = _ => ErrorEnvelope(HttpStatusCode.NotFound, 50001, "扫码会话不存在。");

        // 尽力而为：停码清理失败不能把异常抛进离页/关窗路径。
        await gateway.CancelQrLoginAsync(Guid.NewGuid().ToString("D"));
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
        _platformHttp = new HttpClient(_handler);
        _gateway = new ServerGateway(
            new DeviceIdentityProvider(),
            options => new PlatformClient(
                new PlatformClientOptions { BaseUrl = options.BaseUri!.GetLeftPart(UriPartial.Authority) },
                _platformHttp));
        return _gateway;
    }

    private static HttpResponseMessage TokenEnvelope(string accessToken) => Envelope(new
    {
        accessToken,
        tokenType = "Bearer",
        expiresAt = DateTimeOffset.UtcNow.AddHours(1),
        appKey = "appframework",
        scopes = new[] { "backup.read" },
    });

    private static HttpResponseMessage SessionEnvelope() => Envelope(new
    {
        accessToken = "temp-token",
        expiresAt = ExpiresAt,
        user = new
        {
            userId = TempUserId,
            userName = "temp-user",
            displayName = "临时用户",
            roles = new[] { "engineer" },
            permissions = new[] { "client.action.save", "identity.user.manage" },
            appKeys = Array.Empty<string>(),
            mustChangePassword = false,
            appKey = (string?)null,
        },
    });

    private static HttpResponseMessage LoginEnvelope() => Envelope(new
    {
        accessToken = "user-token",
        expiresAt = ExpiresAt,
        refreshToken = "refresh-token",
        refreshExpiresAt = ExpiresAt.AddDays(7),
        user = new
        {
            userId = TempUserId,
            userName = "operator-1",
            displayName = "操作员一",
            roles = new[] { "operator" },
            permissions = new[] { "client.action.query" },
            appKeys = new[] { "appframework" },
            mustChangePassword = false,
            appKey = "appframework",
            permissionsLocked = true,
        },
    });

    private static HttpResponseMessage Envelope(object data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                isSuccess = true,
                code = 0,
                message = (string?)null,
                data,
                traceId = (string?)null,
            }),
            Encoding.UTF8,
            "application/json"),
    };

    private static HttpResponseMessage ErrorEnvelope(HttpStatusCode status, int code, string message) => new(status)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                isSuccess = false,
                code,
                message,
                data = (object?)null,
                traceId = (string?)null,
            }),
            Encoding.UTF8,
            "application/json"),
    };

    public void Dispose()
    {
        _gateway?.Dispose();
        ConfigManager.SetProvider(null);
        _config?.Dispose();
        _platformHttp?.Dispose();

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

    /// <summary>桩平台端点：按请求路径决定响应，并记录请求形状。</summary>
    private sealed class StubPlatformHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));
            return Respond(request);
        }
    }
}
