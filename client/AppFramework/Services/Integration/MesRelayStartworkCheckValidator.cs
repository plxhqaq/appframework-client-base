using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration;

/// <summary>
/// MES UploadData 开工检查校验器。按请求 ModuleId 精确解析端点；禁用/缺配置放行，
/// 已启用开工检查但地址缺失/无效，或传输、HTTP、解析、响应字段异常时一律 fail-closed。
/// </summary>
public sealed class MesRelayStartworkCheckValidator : IPreTestValidator, IIntegrationEndpointScopedValidator
{
    public const string ValidatorKey = "MES_UPLOAD_DATA_STARTWORK";

    /// <inheritdoc />
    public string EndpointId => IntegrationEndpointIds.MesRelay;

    private readonly IMesRelayApiClient _client;
    private readonly IConfigManager _config;

    public MesRelayStartworkCheckValidator(IMesRelayApiClient client, IConfigManager config)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public string ValidatorId => ValidatorKey;

    public bool IsEnabled
    {
        get
        {
            try
            {
                MesRelayApiSettings settings = _config.Get<MesRelayApiSettings>();
                return MesRelayEndpointResolver.AllModuleIds.Any(moduleId =>
                {
                    MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, moduleId);
                    return endpoint.Enabled && endpoint.StartworkCheckEnabled;
                });
            }
            catch
            {
                // 配置读取本身失败时不能让流水线静默跳过开工检查。
                return true;
            }
        }
    }

    public async Task<PreTestValidationResult> ValidateAsync(
        PreTestValidationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        MesRelayResolvedEndpointSettings endpoint;
        try
        {
            endpoint = MesRelayEndpointResolver.Resolve(
                _config.Get<MesRelayApiSettings>(),
                request.ModuleId);
        }
        catch (Exception ex)
        {
            return Reject("MES_STARTWORK_CONFIG_ERROR", $"MES 开工检查配置读取失败：{ex.Message}");
        }

        if (!endpoint.Enabled || !endpoint.StartworkCheckEnabled)
        {
            return PreTestValidationResult.Permit(ValidatorId);
        }

        if (MesRelayEndpointResolver.FindDuplicateWorkStationCode(_config.Get<MesRelayApiSettings>()) is { } duplicateCode)
        {
            return Reject("MES_STARTWORK_CONFIG_ERROR", $"MES 开工检查工位编码重复：{duplicateCode}");
        }

        if (string.IsNullOrWhiteSpace(endpoint.UploadUrl))
        {
            return Reject(
                "MES_STARTWORK_CONFIG_ERROR",
                $"MES 开工检查已启用但 Base URL 未配置（ModuleId={request.ModuleId}）");
        }

        if (!MesRelayApiClient.TryCreateOperationUri(endpoint.UploadUrl, MesRelayApiClient.StartworkCheckPath, out _))
        {
            return Reject(
                "MES_STARTWORK_CONFIG_ERROR",
                $"MES 开工检查 Base URL 无效，必须为不带查询串/片段的 HTTP/HTTPS 绝对地址（ModuleId={request.ModuleId}）");
        }

        ApiResult<MesRelayUploadDataResponse> result;
        try
        {
            result = await _client.StartworkCheckAsync(new MesRelayStartworkCheckRequest
            {
                LineCode = endpoint.LineCode,
                WorkStationCode = endpoint.WorkStationCode,
                Sn = request.SerialNumber,
            }, request.ModuleId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Reject("MES_STARTWORK_UNREACHABLE", $"MES 开工检查调用异常：{ex.Message}");
        }

        if (!result.IsSuccess)
        {
            string responseDetail = result.Data?.DescribeFailure() ?? string.Empty;
            string message = string.IsNullOrWhiteSpace(result.Message)
                ? "MES 开工检查接口调用失败"
                : result.Message;
            if (!string.IsNullOrWhiteSpace(responseDetail)
                && !message.Contains(responseDetail, StringComparison.Ordinal))
            {
                message = $"{message}；{responseDetail}";
            }

            return Reject("MES_STARTWORK_UNREACHABLE", message);
        }

        MesRelayUploadDataResponse? response = result.Data;
        if (response?.IsSuccess is not true)
        {
            return Reject("MES_STARTWORK_INVALID_RESPONSE", "MES 开工检查响应缺少 isSuccess 或 isSuccess=false");
        }

        if (response.BackResult?.StartCode is not int startCode)
        {
            return Reject("MES_STARTWORK_INVALID_RESPONSE", "MES 开工检查响应缺少 backResult.startCode");
        }

        if (startCode != 10)
        {
            int? ngType = response.BackResult.NgType;
            string? ngTypeDesc = response.BackResult.NgTypeDesc;
            return Reject(
                $"MES_STARTWORK_NG_{ngType?.ToString() ?? "UNKNOWN"}_{startCode}",
                $"MES 开工检查未通过：startCode={startCode}，ngType={ngType?.ToString() ?? "未提供"}，ngTypeDesc={(string.IsNullOrWhiteSpace(ngTypeDesc) ? "未提供" : ngTypeDesc)}");
        }

        return PreTestValidationResult.Permit(ValidatorId);
    }

    private PreTestValidationResult Reject(string code, string message) =>
        PreTestValidationResult.Reject(ValidatorId, code, message);
}
