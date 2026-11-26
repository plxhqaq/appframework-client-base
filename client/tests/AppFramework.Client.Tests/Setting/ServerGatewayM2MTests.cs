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
/// M1 设备接入改 M2M 的护栏：连接凭据从「设备账号/口令」换成「应用 AppKey/ApiKey」，
/// 令牌经平台 SDK <see cref="PlatformClient.RequestServiceTokenAsync"/> 换取，缓存到接近到期再换。
///
/// 手法：ConfigManager 用目录隔离的真实实例顶替静态门面（与 ConfigManagerFacadeBehaviorTests 同一集合串行），
/// 平台侧用桩 <see cref="HttpMessageHandler"/> 回固定信封——验证请求形状（路径/请求头/权限集）与缓存语义，
/// 不依赖真实服务端。构造走 internal 工厂接缝，公开面（IServerGateway）不变。
/// </summary>
[Collection("ConfigManagerFacade")]
public sealed class ServerGatewayM2MTests : IDisposable
{
    private readonly string _baseDir =
        Path.Combine(Path.GetTempPath(), "appfw-servergw", Guid.NewGuid().ToString("N"));

    private readonly StubTokenHandler _handler = new();
    private HttpClient? _platformHttp;
    private ConfigManager? _config;
    private ServerGateway? _gateway;

    [Fact]
    public void Settings_Defaults_DoNotEmbedCredentials()
    {
        var fresh = new ServerConnectionSettings();

        Assert.Equal(string.Empty, fresh.AppKey);
        Assert.Equal(string.Empty, fresh.ApiKey);
        Assert.Equal(string.Empty, fresh.ProductKey);
        Assert.Equal("win-x64", fresh.RuntimeIdentifier);
        Assert.Equal("http://10.1.17.221", fresh.BaseUrl);
        Assert.Equal("http://10.1.17.221/hubs/devices", fresh.HubUrl);
    }

    [Fact]
    public void Options_From_TrimsProductKey_AndUsesCurrentRuntimeIdentifier()
    {
        ServerClientOptions options = ServerClientOptions.From(new ServerConnectionSettings
        {
            ProductKey = "  full-lic  ",
            RuntimeIdentifier = "  win-arm64  ",
        });

        Assert.Equal("full-lic", options.ProductKey);
        Assert.Equal(ServerClientOptions.CurrentRuntimeIdentifier, options.RuntimeIdentifier);

        ServerClientOptions blank = ServerClientOptions.From(new ServerConnectionSettings
        {
            ProductKey = "   ",
            RuntimeIdentifier = "   ",
        });

        Assert.Equal(string.Empty, blank.ProductKey);
        Assert.Equal(ServerClientOptions.CurrentRuntimeIdentifier, blank.RuntimeIdentifier);
    }

    [Theory]
    [InlineData("http://10.1.17.221/hubs/device", "http://10.1.17.221/hubs/devices")]
    [InlineData("http://10.1.17.221/hubs/device/", "http://10.1.17.221/hubs/devices")]
    [InlineData("http://10.1.17.221:8082/hubs/devices", "http://10.1.17.221:8082/hubs/devices")]
    [InlineData("", "")]
    public void Settings_NormalizeLegacyHubUrl(string input, string expected)
    {
        Assert.Equal(expected, ServerConnectionSettings.NormalizeHubUrl(input));
    }

    [Fact]
    public void Options_From_RewritesLegacyHubPath()
    {
        ServerClientOptions options = ServerClientOptions.From(new ServerConnectionSettings
        {
            HubUrl = "http://10.1.17.221/hubs/device",
        });

        Assert.Equal(new Uri("http://10.1.17.221/hubs/devices"), options.HubUri);
    }

    [Theory]
    [InlineData("  appframework  ", "  pk-demo  ", true)]
    [InlineData("appframework", "", false)]
    [InlineData("", "pk-demo", false)]
    [InlineData("   ", "   ", false)]
    public void Options_From_TrimsCredentials_AndRequiresBoth(string appKey, string apiKey, bool expected)
    {
        ServerClientOptions options = ServerClientOptions.From(new ServerConnectionSettings
        {
            AppKey = appKey,
            ApiKey = apiKey,
        });

        Assert.Equal(expected, options.HasCredentials);
        if (expected)
        {
            Assert.Equal("appframework", options.AppKey);
            Assert.Equal("pk-demo", options.ApiKey);
        }
    }

    [Fact]
    public void Gateway_Disabled_WhenEnabledWithoutCredentials()
    {
        UseSettings(new ServerConnectionSettings { Enabled = true });
        ServerGateway gateway = CreateGateway();

        Assert.Equal(ServerConnectionState.Disabled, gateway.State);
    }

    [Fact]
    public void Gateway_Offline_WhenEnabledWithCredentials()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();

        Assert.Equal(ServerConnectionState.Offline, gateway.State);
    }

    [Fact]
    public async Task GetAccessToken_RequestsM2MToken_AndCaches()
    {
        UseSettings(EnabledSettings());
        ServerGateway gateway = CreateGateway();

        string? first = await gateway.GetAccessTokenAsync();
        string? second = await gateway.GetAccessTokenAsync();

        Assert.Equal("m2m-token-1", first);
        Assert.Equal(first, second);
        Assert.Single(_handler.Requests);

        HttpRequestMessage request = _handler.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v1/apps/token", request.RequestUri!.AbsolutePath);
        Assert.Equal("appframework", request.Headers.GetValues("X-App-Key").Single());
        Assert.Equal("pk-device-001", request.Headers.GetValues("X-Api-Key").Single());

        // 权限集是设备实际要用的客户端端点（检查更新/文档/备份/授权只读），不多要管理端权限。
        string body = _handler.Bodies[0];
        Assert.Contains("versions.release.read", body);
        Assert.Contains("versions.artifact.download", body);
        Assert.Contains("document.read", body);
        Assert.Contains("backup.read", body);
        Assert.Contains("backup.create", body);
        Assert.Contains("license.read", body);
    }

    [Fact]
    public async Task GetAccessToken_Renews_WhenCachedTokenNearExpiry()
    {
        UseSettings(EnabledSettings());
        _handler.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30);
        ServerGateway gateway = CreateGateway();

        await gateway.GetAccessTokenAsync();
        string? renewed = await gateway.GetAccessTokenAsync();

        Assert.Equal("m2m-token-2", renewed);
        Assert.Equal(2, _handler.Requests.Count);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNull_WhenCredentialsMissing()
    {
        UseSettings(new ServerConnectionSettings { Enabled = true });
        ServerGateway gateway = CreateGateway();

        Assert.Null(await gateway.GetAccessTokenAsync());
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task GetAccessToken_ReturnsNull_WhenConnectionDisabled()
    {
        UseSettings(new ServerConnectionSettings { Enabled = false, AppKey = "appframework", ApiKey = "pk-device-001" });
        ServerGateway gateway = CreateGateway();

        Assert.Null(await gateway.GetAccessTokenAsync());
        Assert.Empty(_handler.Requests);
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

    /// <summary>桩平台端点：按 <see cref="ExpiresAt"/> 回 M2M 令牌信封，并记录请求形状。</summary>
    private sealed class StubTokenHandler : HttpMessageHandler
    {
        private int _issued;

        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(1);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));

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
                },
                traceId = (string?)null,
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json"),
            };
        }
    }
}
