using System.Text.Json;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Module.Integration;
using AppFramework.Services.Integration;

namespace AppFramework.Client.Tests.Integration;

public sealed class MesRelayStartworkCheckValidatorTests
{
    [Fact]
    public async Task DisabledOrMissingModule_PermitsWithoutCallingClient()
    {
        using MesRelayTestConfig config = new();
        StubClient client = new();
        MesRelayStartworkCheckValidator validator = new(client, config.Manager);

        PreTestValidationResult missing = await validator.ValidateAsync(Request("Capacitance"));
        config.Set(new MesRelayApiSettings
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
        });
        PreTestValidationResult otherModule = await validator.ValidateAsync(Request("Capacitance"));

        Assert.True(missing.IsPermitted);
        Assert.True(otherModule.IsPermitted);
        Assert.Equal(0, client.CallCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("http://[invalid")]
    [InlineData("ftp://example.com/api")]
    [InlineData("http://example.com/api?token=secret")]
    [InlineData("http://example.com/api#fragment")]
    public async Task EnabledWithMissingOrInvalidUrl_RejectsWithoutCallingClient(string? uploadUrl)
    {
        using MesRelayTestConfig config = new();
        MesRelayApiSettings settings = EnabledSettings("InternalResistance");
        settings.UploadUrl = uploadUrl!;
        config.Set(settings);
        StubClient client = new();
        MesRelayStartworkCheckValidator validator = new(client, config.Manager);

        PreTestValidationResult result = await validator.ValidateAsync(Request("InternalResistance"));

        Assert.False(result.IsPermitted);
        Assert.Contains("MES_STARTWORK_CONFIG_ERROR", result.Code);
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task StartCodeTen_PermitsAndSendsConfiguredRequest()
    {
        using MesRelayTestConfig config = new();
        MesRelayApiSettings settings = EnabledSettings("EcgResistance");
        MesRelayTypeEndpointSettings endpoint = GetEndpoint(settings, "EcgResistance");
        endpoint.LineCode = "LINE-ECG";
        endpoint.WorkStationCode = "ECG-STATION";
        config.Set(settings);
        StubClient client = new();
        MesRelayStartworkCheckValidator validator = new(client, config.Manager);

        PreTestValidationResult result = await validator.ValidateAsync(Request("EcgResistance"));

        Assert.True(result.IsPermitted);
        Assert.NotNull(client.Request);
        Assert.Equal("EcgResistance", client.ModuleId);
        Assert.Equal("LINE-ECG", client.Request.LineCode);
        Assert.Equal("ECG-STATION", client.Request.WorkStationCode);
        Assert.Equal("SN-ECG", client.Request.Sn);
    }

    [Theory]
    [InlineData(20, 7, "夹具未闭合")]
    [InlineData(0, null, null)]
    [InlineData(99, 9, "未知拒绝")]
    public async Task NonTenStartCode_RejectsAndIncludesNgDetails(int startCode, int? ngType, string? description)
    {
        using MesRelayTestConfig config = new();
        config.Set(EnabledSettings("InsulationResistance"));
        StubClient client = new() { Result = Success(startCode, ngType, description) };
        MesRelayStartworkCheckValidator validator = new(client, config.Manager);

        PreTestValidationResult result = await validator.ValidateAsync(Request("InsulationResistance"));

        Assert.False(result.IsPermitted);
        Assert.Contains($"startCode={startCode}", result.Message);
        Assert.Contains($"ngType={ngType?.ToString() ?? "未提供"}", result.Message);
        Assert.Contains(description ?? "未提供", result.Message);
    }

    [Fact]
    public async Task BusinessFailure_RejectsAndIncludesErrorAndExceptionMessages()
    {
        using MesRelayTestConfig config = new();
        config.Set(EnabledSettings("Capacitance"));
        using JsonDocument exception = JsonDocument.Parse("{\"detail\":\"连接超时\"}");
        StubClient client = new()
        {
            Result = ApiResult<MesRelayUploadDataResponse>.Fail(
                "HTTP 500",
                statusCode: 500,
                data: new MesRelayUploadDataResponse
                {
                    IsSuccess = false,
                    ErrorMsg = "数据库不可用",
                    ExceptionMsg = exception.RootElement.Clone(),
                }),
        };
        MesRelayStartworkCheckValidator validator = new(client, config.Manager);

        PreTestValidationResult result = await validator.ValidateAsync(Request("Capacitance"));

        Assert.False(result.IsPermitted);
        Assert.Contains("数据库不可用", result.Message);
        Assert.Contains("连接超时", result.Message);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"isSuccess\":true}")]
    [InlineData("{\"isSuccess\":true,\"backResult\":{}}")]
    [InlineData("{\"isSuccess\":false,\"backResult\":{\"startCode\":10}}")]
    public async Task MissingOrFalseSuccessFields_RejectFailClosed(string responseJson)
    {
        using MesRelayTestConfig config = new();
        config.Set(EnabledSettings("InternalResistance"));
        MesRelayUploadDataResponse response = JsonSerializer.Deserialize<MesRelayUploadDataResponse>(responseJson)!;
        StubClient client = new() { Result = ApiResult<MesRelayUploadDataResponse>.Ok(response, 200) };
        MesRelayStartworkCheckValidator validator = new(client, config.Manager);

        PreTestValidationResult result = await validator.ValidateAsync(Request("InternalResistance"));

        Assert.False(result.IsPermitted);
        Assert.Contains("MES_STARTWORK_INVALID_RESPONSE", result.Code);
    }

    [Fact]
    public async Task ClientException_RejectsAndCallerCancellation_Propagates()
    {
        using MesRelayTestConfig config = new();
        config.Set(EnabledSettings("InternalResistance"));
        StubClient failed = new() { Exception = new HttpRequestException("network down") };
        MesRelayStartworkCheckValidator validator = new(failed, config.Manager);

        PreTestValidationResult result = await validator.ValidateAsync(Request("InternalResistance"));

        Assert.False(result.IsPermitted);
        Assert.Contains("network down", result.Message);

        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        StubClient canceled = new() { Exception = new OperationCanceledException(cancellation.Token) };
        MesRelayStartworkCheckValidator canceledValidator = new(canceled, config.Manager);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => canceledValidator.ValidateAsync(Request("InternalResistance"), cancellation.Token));
    }

    [Fact]
    public void IsEnabled_ReflectsAnyModuleStartworkSwitch()
    {
        using MesRelayTestConfig config = new();
        StubClient client = new();
        MesRelayStartworkCheckValidator validator = new(client, config.Manager);
        Assert.False(validator.IsEnabled);

        MesRelayApiSettings settings = new()
        {
            TypeEndpoints =
            [
                new MesRelayTypeEndpointSettings
                {
                    ModuleId = "Capacitance",
                    Enabled = true,
                    StartworkCheckEnabled = true,
                },
            ],
        };
        config.Set(settings);

        Assert.True(validator.IsEnabled);
    }

    private static MesRelayApiSettings EnabledSettings(string moduleId)
    {
        MesRelayApiSettings settings = new()
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
        };
        if (moduleId != MesRelayEndpointResolver.InternalResistanceModuleId)
        {
            settings.TypeEndpoints =
            [
                new MesRelayTypeEndpointSettings
                {
                    ModuleId = moduleId,
                    Enabled = true,
                    UploadUrl = $"http://{moduleId.ToLowerInvariant()}.example/api",
                    StartworkCheckEnabled = true,
                },
            ];
        }
        return settings;
    }

    private static MesRelayTypeEndpointSettings GetEndpoint(MesRelayApiSettings settings, string moduleId) =>
        settings.TypeEndpoints.Single(endpoint => endpoint.ModuleId == moduleId);

    private static PreTestValidationRequest Request(string moduleId) => new("1#", "Station", "SN-ECG")
    {
        ModuleId = moduleId,
    };

    private static ApiResult<MesRelayUploadDataResponse> Success(int startCode, int? ngType, string? description) =>
        ApiResult<MesRelayUploadDataResponse>.Ok(new MesRelayUploadDataResponse
        {
            IsSuccess = true,
            BackResult = new MesRelayStartworkCheckResult
            {
                StartCode = startCode,
                NgType = ngType,
                NgTypeDesc = description,
            },
        }, 200);

    private sealed class StubClient : IMesRelayApiClient
    {
        public int CallCount { get; private set; }
        public MesRelayStartworkCheckRequest? Request { get; private set; }
        public string? ModuleId { get; private set; }
        public ApiResult<MesRelayUploadDataResponse> Result { get; set; } = Success(10, null, null);
        public Exception? Exception { get; set; }

        public Task<ApiResult<MesRelayUploadDataResponse>> StartworkCheckAsync(
            MesRelayStartworkCheckRequest request,
            string? moduleId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            Request = request;
            ModuleId = moduleId;
            return Exception is null
                ? Task.FromResult(Result)
                : Task.FromException<ApiResult<MesRelayUploadDataResponse>>(Exception);
        }

        public Task<ApiResult<MesRelayUploadDataResponse>> FinishworkAsync(
            MesRelayFinishworkRequest request,
            string? moduleId,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Start-work validation must not call Finishwork.");
    }
}
