using System.Diagnostics.CodeAnalysis;
using System.Text;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.WebApi.MesRelay;

/// <summary>MES UploadData 接口客户端（按模块独立 Base URL，明文 JSON POST，无 Token）。</summary>
public sealed class MesRelayApiClient : IMesRelayApiClient
{
    public const string LogSource = "MesRelay";
    public const string StartworkCheckPath = "UploadData/StartworkCheck";
    public const string FinishworkPath = "UploadData/Finishwork";

    private readonly HttpClient _httpClient;
    private readonly IConfigManager _config;
    private readonly IAppLogger _logger;

    public MesRelayApiClient(HttpClient httpClient, IConfigManager config, IAppLogger logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<ApiResult<MesRelayUploadDataResponse>> StartworkCheckAsync(
        MesRelayStartworkCheckRequest request,
        string? moduleId,
        CancellationToken cancellationToken = default) =>
        SendAsync(request, moduleId, StartworkCheckPath, startwork: true, cancellationToken);

    public Task<ApiResult<MesRelayUploadDataResponse>> FinishworkAsync(
        MesRelayFinishworkRequest request,
        string? moduleId,
        CancellationToken cancellationToken = default) =>
        SendAsync(request, moduleId, FinishworkPath, startwork: false, cancellationToken);

    private async Task<ApiResult<MesRelayUploadDataResponse>> SendAsync<TRequest>(
        TRequest request,
        string? moduleId,
        string operationPath,
        bool startwork,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        MesRelayApiSettings settings = _config.Get<MesRelayApiSettings>();
        string moduleIdForLog = string.IsNullOrWhiteSpace(moduleId) ? "(unknown)" : moduleId;
        MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, moduleId);
        if (MesRelayEndpointResolver.FindDuplicateWorkStationCode(settings) is { } duplicateCode)
        {
            string duplicateMessage = $"MES UploadData 工位编码重复：{duplicateCode}（ModuleId={moduleIdForLog}）";
            _logger.Error(duplicateMessage, LogSource, category: LogCategory.Config);
            return ApiResult<MesRelayUploadDataResponse>.Fail(duplicateMessage);
        }
        string operationName = startwork ? "StartworkCheck" : "Finishwork";
        bool operationEnabled = startwork ? endpoint.StartworkCheckEnabled : endpoint.FinishworkEnabled;
        string configuredHost = Uri.TryCreate(endpoint.UploadUrl, UriKind.Absolute, out Uri? configuredUri)
            ? configuredUri.Host
            : "(未配置)";

        if (!endpoint.Enabled || !operationEnabled || string.IsNullOrWhiteSpace(endpoint.UploadUrl))
        {
            string configurationErrorMessage =
                $"MES UploadData {operationName} 未启用或 Base URL 未配置（ModuleId={moduleIdForLog}，URL主机={configuredHost}）";
            _logger.Error(configurationErrorMessage, LogSource, category: LogCategory.Config);
            return ApiResult<MesRelayUploadDataResponse>.Fail(configurationErrorMessage);
        }

        if (!TryCreateOperationUri(endpoint.UploadUrl, operationPath, out Uri? operationUri))
        {
            string configurationErrorMessage =
                $"MES UploadData Base URL 必须是有效的 HTTP/HTTPS 绝对地址且不能包含查询串或片段（ModuleId={moduleIdForLog}，URL主机={configuredHost}）";
            _logger.Error(configurationErrorMessage, LogSource, category: LogCategory.Config);
            return ApiResult<MesRelayUploadDataResponse>.Fail(configurationErrorMessage);
        }

        if (request is MesRelayStartworkCheckRequest startRequest)
        {
            if (string.IsNullOrWhiteSpace(startRequest.LineCode)) startRequest.LineCode = endpoint.LineCode;
            if (string.IsNullOrWhiteSpace(startRequest.WorkStationCode)) startRequest.WorkStationCode = endpoint.WorkStationCode;
        }
        else if (request is MesRelayFinishworkRequest finishRequest)
        {
            if (string.IsNullOrWhiteSpace(finishRequest.LineCode)) finishRequest.LineCode = endpoint.LineCode;
            if (string.IsNullOrWhiteSpace(finishRequest.WorkStationCode)) finishRequest.WorkStationCode = endpoint.WorkStationCode;
        }

        string logContext = $"ModuleId={moduleIdForLog}，URL主机={operationUri.Host}，接口={operationName}";
        string sn = request switch
        {
            MesRelayStartworkCheckRequest start => start.Sn ?? string.Empty,
            MesRelayFinishworkRequest finish => finish.Sn ?? string.Empty,
            _ => string.Empty,
        };
        using HttpRequestMessage message = new(HttpMethod.Post, operationUri)
        {
            Content = new StringContent(WebApiJson.Serialize(request), Encoding.UTF8, "application/json")
        };

        RawHttpResponse raw = await WebApiHttp.SendAsync(
            _httpClient,
            message,
            WebApiHttp.ResolveTimeout(endpoint.TimeoutSeconds),
            cancellationToken).ConfigureAwait(false);

        ApiResult<MesRelayUploadDataResponse> result = WebApiHttp.ToResult<MesRelayUploadDataResponse>(
            raw,
            isBusinessSuccess: response => response.IsSuccess == true,
            businessMessage: response => response.DescribeFailure());

        if (!result.IsSuccess)
        {
            _logger.Error($"MES UploadData {operationName} 失败：SN={sn}，{logContext}，{result.Message}", result.Exception, LogSource, category: LogCategory.External);
        }
        else if (startwork && result.Data?.BackResult is { StartCode: not 10 } startResult)
        {
            _logger.Warn(
                $"MES UploadData 开工检查未通过：SN={sn}，{logContext}，startCode={startResult.StartCode}，ngType={startResult.NgType}，ngTypeDesc={startResult.NgTypeDesc}",
                LogSource,
                category: LogCategory.External);
        }
        else
        {
            _logger.Info($"MES UploadData {operationName} 成功：SN={sn}，{logContext}", LogSource, category: LogCategory.External);
        }

        return result;
    }

    /// <summary>把服务 Base URL 与固定相对路由拼接，避免 Uri 相对解析丢掉 Base URL 的最后一段。</summary>
    public static bool TryCreateOperationUri(string? baseUrl, string operationPath, [NotNullWhen(true)] out Uri? operationUri)
    {
        operationUri = null;
        if (string.IsNullOrWhiteSpace(baseUrl)
            || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment))
        {
            return false;
        }

        operationUri = new Uri($"{baseUrl.Trim().TrimEnd('/')}/{operationPath.TrimStart('/')}", UriKind.Absolute);
        return true;
    }
}
