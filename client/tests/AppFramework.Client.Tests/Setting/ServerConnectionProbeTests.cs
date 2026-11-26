using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Platform.Client;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// 快捷服务器连接设置窗的「测试连接」护栏：探测按网关同口径（地址解析、M2M 令牌、设备权限集），
/// 只返回分类结果，不触碰网关状态；失败分类要能把现场指向「地址/网络」还是「凭据/权限」。
/// </summary>
public sealed class ServerConnectionProbeTests
{
    [Fact]
    public async Task Probe_InvalidUrl_WhenAddressIsNotHttp()
    {
        ServerConnectionProbeResult result = await RunAsync(
            new StubHandler(_ => throw new InvalidOperationException("不应发起请求")),
            new ServerConnectionSettings { BaseUrl = "10.1.17.221", AppKey = "app", ApiKey = "key" });

        Assert.False(result.Success);
        Assert.Equal(ServerConnectionProbeFailure.InvalidUrl, result.Failure);
    }

    [Fact]
    public async Task Probe_MissingCredentials_WhenApiKeyBlank()
    {
        ServerConnectionProbeResult result = await RunAsync(
            new StubHandler(_ => throw new InvalidOperationException("不应发起请求")),
            new ServerConnectionSettings { BaseUrl = "http://10.1.17.221", AppKey = "app", ApiKey = "  " });

        Assert.False(result.Success);
        Assert.Equal(ServerConnectionProbeFailure.MissingCredentials, result.Failure);
    }

    [Fact]
    public async Task Probe_RequestsM2MToken_WithDeviceScopes()
    {
        var handler = new StubHandler(_ => SuccessEnvelope(DateTimeOffset.UtcNow.AddHours(1)));

        ServerConnectionProbeResult result = await RunAsync(handler);

        Assert.True(result.Success);
        Assert.NotNull(result.TokenExpiresAt);
        Assert.NotNull(handler.Request);
        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("/api/v1/apps/token", handler.Request.RequestUri!.AbsolutePath);
        Assert.Equal("appframework", handler.Request.Headers.GetValues("X-App-Key").Single());
        Assert.Equal("pk-device-001", handler.Request.Headers.GetValues("X-Api-Key").Single());
        Assert.Contains("backup.create", handler.Body);
        Assert.Contains("license.read", handler.Body);
    }

    [Fact]
    public async Task Probe_Unauthorized_WhenApiKeyRejected()
    {
        var handler = new StubHandler(_ => Json(
            HttpStatusCode.Unauthorized,
            new { isSuccess = false, code = 603, message = "API Key 无效", data = (object?)null, traceId = (string?)null }));

        ServerConnectionProbeResult result = await RunAsync(handler);

        Assert.False(result.Success);
        Assert.Equal(ServerConnectionProbeFailure.Unauthorized, result.Failure);
        Assert.Equal(603, result.ApiCode);
        Assert.Equal(401, result.HttpStatus);
    }

    [Fact]
    public async Task Probe_ServerError_WhenPlatformUnavailable()
    {
        var handler = new StubHandler(_ => Json(
            HttpStatusCode.ServiceUnavailable,
            new { isSuccess = false, code = 17, message = "服务暂不可用", data = (object?)null, traceId = (string?)null }));

        ServerConnectionProbeResult result = await RunAsync(handler);

        Assert.False(result.Success);
        Assert.Equal(ServerConnectionProbeFailure.ServerError, result.Failure);
    }

    [Fact]
    public async Task Probe_Timeout_WhenRequestIsCanceled()
    {
        var handler = new StubHandler(_ => throw new TaskCanceledException("timeout"));

        ServerConnectionProbeResult result = await RunAsync(handler);

        Assert.False(result.Success);
        Assert.Equal(ServerConnectionProbeFailure.Timeout, result.Failure);
    }

    [Fact]
    public async Task Probe_Network_WhenConnectionRefused()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("refused"));

        ServerConnectionProbeResult result = await RunAsync(handler);

        Assert.False(result.Success);
        Assert.Equal(ServerConnectionProbeFailure.Network, result.Failure);
    }

    private static Task<ServerConnectionProbeResult> RunAsync(
        StubHandler handler,
        ServerConnectionSettings? settings = null)
    {
        settings ??= new ServerConnectionSettings
        {
            BaseUrl = "http://10.1.17.221",
            AppKey = "appframework",
            ApiKey = "pk-device-001",
        };

        var client = new PlatformClient(
            new PlatformClientOptions
            {
                BaseUrl = "http://10.1.17.221",
                ClientVersion = "1.0.0.0",
                RuntimeIdentifier = "win-x64",
                Timeout = TimeSpan.FromSeconds(10),
            },
            new HttpClient(handler));

        return ServerConnectionProbe.TestAsync(settings, _ => client, timeoutSeconds: 5, CancellationToken.None);
    }

    private static HttpResponseMessage SuccessEnvelope(DateTimeOffset expiresAt) => Json(
        HttpStatusCode.OK,
        new
        {
            isSuccess = true,
            code = 0,
            message = (string?)null,
            data = new
            {
                accessToken = "m2m-token",
                tokenType = "Bearer",
                expiresAt,
                appKey = "appframework",
                scopes = new[] { "backup.create" },
            },
            traceId = (string?)null,
        });

    private static HttpResponseMessage Json(HttpStatusCode status, object envelope) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json"),
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request);
        }
    }
}
