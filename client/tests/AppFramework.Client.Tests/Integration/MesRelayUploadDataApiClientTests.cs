using System.Net;
using System.Text.Json;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;

namespace AppFramework.Client.Tests.Integration;

public sealed class MesRelayUploadDataApiClientTests
{
    [Theory]
    [InlineData("InternalResistance")]
    [InlineData("InsulationResistance")]
    [InlineData("Capacitance")]
    [InlineData("EcgResistance")]
    public async Task StartworkCheck_RoutesExactlyAndSendsPlainLowercaseJson(string moduleId)
    {
        using MesRelayTestConfig config = new();
        config.Set(SettingsForAllModules());
        MesRelayTestHttpHandler handler = new();
        using HttpClient http = new(handler);
        MesRelayApiClient client = new(http, config.Manager, new MesRelayTestLogger());

        var result = await client.StartworkCheckAsync(
            new MesRelayStartworkCheckRequest { LineCode = "LINE", Sn = "SN-1" },
            moduleId);

        Assert.True(result.IsSuccess, result.Message);
        MesRelayCapturedRequest request = Assert.Single(handler.Requests);
        Assert.Equal($"http://relay.example/api/UploadData/StartworkCheck", request.Uri?.AbsoluteUri);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Null(request.Authorization);
        Assert.Equal("application/json", request.ContentType);
        using JsonDocument body = JsonDocument.Parse(request.Body);
        Assert.Equal("LINE", body.RootElement.GetProperty("lineCode").GetString());
        Assert.Equal(moduleId, body.RootElement.GetProperty("workStationCode").GetString());
        Assert.Equal("SN-1", body.RootElement.GetProperty("sn").GetString());
        Assert.False(body.RootElement.TryGetProperty("LineCode", out _));
        Assert.False(body.RootElement.TryGetProperty("token", out _));
    }

    [Fact]
    public async Task Finishwork_UsesFinishRouteAndConfiguredWorkStationCode()
    {
        using MesRelayTestConfig config = new();
        config.Set(SettingsForAllModules());
        MesRelayTestHttpHandler handler = new();
        using HttpClient http = new(handler);
        MesRelayApiClient client = new(http, config.Manager, new MesRelayTestLogger());

        var result = await client.FinishworkAsync(
            new MesRelayFinishworkRequest
            {
                LineCode = "LINE",
                WorkStationCode = "CAP-CUSTOM",
                Sn = "SN-1",
                WorkStationResult = 20,
            },
            "Capacitance");

        Assert.True(result.IsSuccess, result.Message);
        MesRelayCapturedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("http://relay.example/api/UploadData/Finishwork", request.Uri?.AbsoluteUri);
        using JsonDocument body = JsonDocument.Parse(request.Body);
        Assert.Equal("CAP-CUSTOM", body.RootElement.GetProperty("workStationCode").GetString());
        Assert.Equal(20, body.RootElement.GetProperty("workStationResult").GetInt32());
    }

    [Theory]
    [InlineData("http://[invalid")]
    [InlineData("ftp://example.com/api")]
    [InlineData("relative/path")]
    [InlineData("http://example.com/api?token=secret")]
    [InlineData("http://example.com/api#fragment")]
    public async Task InvalidBaseUrl_DoesNotSendHttp(string uploadUrl)
    {
        using MesRelayTestConfig config = new();
        config.Set(new MesRelayApiSettings
        {
            Enabled = true,
            UploadUrl = uploadUrl,
            StartworkCheckEnabled = true,
        });
        MesRelayTestHttpHandler handler = new();
        using HttpClient http = new(handler);
        MesRelayApiClient client = new(http, config.Manager, new MesRelayTestLogger());

        var result = await client.StartworkCheckAsync(new(), "InternalResistance");

        Assert.False(result.IsSuccess);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("UnknownModule")]
    [InlineData("insulationresistance")]
    public async Task MissingOrUnknownModule_NeverFallsBackToInternalEndpoint(string? moduleId)
    {
        using MesRelayTestConfig config = new();
        config.Set(new MesRelayApiSettings
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
        });
        MesRelayTestHttpHandler handler = new();
        using HttpClient http = new(handler);
        MesRelayApiClient client = new(http, config.Manager, new MesRelayTestLogger());

        var result = await client.StartworkCheckAsync(new(), moduleId);

        Assert.False(result.IsSuccess);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task OperationSwitchIsIndependent_DisabledFinishDoesNotSend()
    {
        using MesRelayTestConfig config = new();
        config.Set(new MesRelayApiSettings
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
            FinishworkEnabled = false,
        });
        MesRelayTestHttpHandler handler = new();
        using HttpClient http = new(handler);
        MesRelayApiClient client = new(http, config.Manager, new MesRelayTestLogger());

        var result = await client.FinishworkAsync(new(), "InternalResistance");

        Assert.False(result.IsSuccess);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task BusinessFailure_PreservesErrorAndExceptionDetails()
    {
        using MesRelayTestConfig config = new();
        config.Set(new MesRelayApiSettings
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
        });
        MesRelayTestHttpHandler handler = new(_ => MesRelayTestHttpHandler.Json(
            HttpStatusCode.OK,
            """{"httpStatusCode":500,"isSuccess":false,"errorMsg":"服务异常","exceptionMsg":"数据库连接失败"}"""));
        using HttpClient http = new(handler);
        MesRelayApiClient client = new(http, config.Manager, new MesRelayTestLogger());

        var result = await client.StartworkCheckAsync(new(), "InternalResistance");

        Assert.False(result.IsSuccess);
        Assert.Contains("服务异常", result.Message);
        Assert.Contains("数据库连接失败", result.Message);
    }

    [Fact]
    public async Task MalformedResponse_ReturnsFailureWithoutThrowing()
    {
        using MesRelayTestConfig config = new();
        config.Set(new MesRelayApiSettings
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
        });
        MesRelayTestHttpHandler handler = new(_ => MesRelayTestHttpHandler.Json(
            HttpStatusCode.OK,
            "not-json"));
        using HttpClient http = new(handler);
        MesRelayApiClient client = new(http, config.Manager, new MesRelayTestLogger());

        var result = await client.StartworkCheckAsync(new(), "InternalResistance");

        Assert.False(result.IsSuccess);
        Assert.Null(result.Data);
    }

    private static MesRelayApiSettings SettingsForAllModules()
    {
        MesRelayApiSettings settings = new()
        {
            Enabled = true,
            UploadUrl = "http://relay.example/api",
            StartworkCheckEnabled = true,
            FinishworkEnabled = true,
            TypeEndpoints = MesRelayEndpointResolver.TypeModuleIds.Select(moduleId => new MesRelayTypeEndpointSettings
            {
                ModuleId = moduleId,
                Enabled = true,
                StartworkCheckEnabled = true,
                FinishworkEnabled = true,
            }).ToList(),
        };
        return settings;
    }
}
