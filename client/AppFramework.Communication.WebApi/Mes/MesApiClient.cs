using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.WebApi.Mes
{
    /// <summary>
    /// 基于 HttpClient 的 MES 接口实现。
    /// 接口地址、凭据与超时均来自配置系统，修改 MesApi.json 后下次调用即生效，无需重启。
    /// </summary>
    public sealed class MesApiClient : IMesApiClient
    {
        /// <summary>
        /// 日志来源标识
        /// </summary>
        public const string LogSource = "MesApi";

        private const string TokenHeaderName = "token";
        private const string AppIdHeaderName = "appid";

        private readonly HttpClient _httpClient;
        private readonly IConfigManager _config;
        private readonly IAppLogger _logger;
        private readonly TokenManager _tokens;
        private readonly IntegrationHttpExecutor _executor;

        public MesApiClient(HttpClient httpClient, IConfigManager config, IAppLogger logger)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _tokens = new TokenManager(FetchTokenAsync);
            _executor = new IntegrationHttpExecutor(_httpClient);
        }

        #region 异步

        /// <inheritdoc />
        public async Task<ApiResult<MesSendResponse>> SendValueAsync(MesSendValue value, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(value);

            MesApiSettings settings = _config.Get<MesApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.SendValuesUrl))
            {
                _logger.Error("MesApi.json 中 SendValuesUrl 未配置，已跳过上报", LogSource, category: LogCategory.Config);
                return ApiResult<MesSendResponse>.Fail("SendValuesUrl 未配置");
            }

            string body = WebApiJson.Serialize(value);
            ApiResult<MesSendResponse> result = await PostSendValueAsync(settings, body, await _tokens
                .GetAsync(cancellationToken)
                .ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

            // 收到了响应但业务失败，怀疑 Token 过期，刷新后重试一次；
            // 网络不通时重试没有意义，因此仅在 HasResponse 时才重试
            if (result.HasResponse && !result.IsSuccess)
            {
                _logger.Warn($"MES 上报失败（HTTP {result.StatusCode}）：{result.Message}，刷新 Token 后重试", LogSource, category: LogCategory.External);
                _tokens.Invalidate();
                result = await PostSendValueAsync(settings, body, await _tokens
                    .GetAsync(cancellationToken)
                    .ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            }

            // 逐次成功不在业务层重记：传输层已落「HTTP POST … → 200（ms）」，
            // 这里只说业务结论（失败），避免一次调用两条日志
            if (!result.IsSuccess)
            {
                _logger.Error($"MES 上报失败：SN={value.SnNo}，{result.Message}", result.Exception, LogSource, category: LogCategory.External);
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<ApiResult<MesSendResponse>>> SendValuesAsync(IEnumerable<MesSendValue> values, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(values);

            List<ApiResult<MesSendResponse>> results = [];
            foreach (MesSendValue value in values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await SendValueAsync(value, cancellationToken).ConfigureAwait(false));
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<ApiResult<MesTestPermitResponse>> CheckTestPermitAsync(MesTestPermitRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            MesApiSettings settings = _config.Get<MesApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.TestPermitUrl))
            {
                _logger.Error("MesApi.json 中 TestPermitUrl 未配置，无法执行过漏站校验", LogSource, category: LogCategory.Config);
                return ApiResult<MesTestPermitResponse>.Fail("TestPermitUrl 未配置");
            }

            // 该接口以 GET + RequestKey 查询参数传递 json。
            // RequestKey 中可能含用户名与密码，因此日志一律只记录去掉查询串的地址。
            string url = BuildTestPermitUrl(settings.TestPermitUrl, request);

            ApiResult<MesTestPermitResponse> result = await _executor.SendAsync<MesTestPermitResponse>(
                new IntegrationHttpCall(
                    "Mes",
                    "TestPermit",
                    HttpMethod.Get,
                    url,
                    TimeoutSeconds: settings.TimeoutSeconds,
                    SerialNumber: request.ProductId),
                isBusinessSuccess: null,
                businessMessage: response => string.IsNullOrWhiteSpace(response.ErrorInfo) ? null : response.ErrorInfo,
                cancellationToken).ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                _logger.Error($"MES 过漏站校验失败：SN={request.ProductId}，{result.Message}", result.Exception, LogSource, category: LogCategory.External);
            }
            else if (result.Data is not null && !result.Data.IsPermitted)
            {
                _logger.Warn($"MES 过漏站校验未通过：SN={request.ProductId}，ErrorCode={result.Data.ErrorCode}，ErrorInfo={result.Data.ErrorInfo}", LogSource, category: LogCategory.External);
            }
            else
            {
                _logger.Debug($"MES 过漏站校验通过：SN={request.ProductId}", LogSource, category: LogCategory.External);
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<bool> IsTestPermittedAsync(
            string productId,
            string fixtureId,
            string? computerId = null,
            string? userName = null,
            string? password = null,
            string? station = null,
            string? manufacturingOrder = null,
            CancellationToken cancellationToken = default)
        {
            MesTestPermitRequest request = new()
            {
                ProductId = productId,
                FixtureId = fixtureId,
                ComputerId = computerId ?? Environment.MachineName,
                UserName = userName ?? string.Empty,
                Password = password ?? string.Empty,
                Station = station ?? string.Empty,
                ManufacturingOrder = manufacturingOrder ?? string.Empty
            };

            ApiResult<MesTestPermitResponse> result = await CheckTestPermitAsync(request, cancellationToken).ConfigureAwait(false);
            return result.Data?.IsPermitted ?? false;
        }

        /// <inheritdoc />
        public async Task<bool> RefreshTokenAsync(CancellationToken cancellationToken = default)
        {
            _tokens.Invalidate();
            return !string.IsNullOrEmpty(await _tokens.GetAsync(cancellationToken).ConfigureAwait(false));
        }

        /// <inheritdoc />
        public async Task<ApiResult<MesTestUploadResponse>> UploadTestResultAsync(MesTestUploadRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            MesApiSettings settings = _config.Get<MesApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.TestUploadUrl))
            {
                _logger.Error("MesApi.json 中 TestUploadUrl 未配置，无法上传测试结果", LogSource, category: LogCategory.Config);
                return ApiResult<MesTestUploadResponse>.Fail("TestUploadUrl 未配置");
            }

            string body = WebApiJson.Serialize(request);

            ApiResult<MesTestUploadResponse> result = await _executor.SendAsync<MesTestUploadResponse>(
                new IntegrationHttpCall(
                    "Mes",
                    "UploadTestResult",
                    HttpMethod.Post,
                    settings.TestUploadUrl,
                    body,
                    TimeoutSeconds: settings.TimeoutSeconds,
                    SerialNumber: request.ProductId),
                isBusinessSuccess: null,
                businessMessage: response => string.IsNullOrWhiteSpace(response.ErrorInfo) ? null : response.ErrorInfo,
                cancellationToken).ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                _logger.Error($"MES 测试结果上传失败：SN={request.ProductId}，{result.Message}", result.Exception, LogSource, category: LogCategory.External);
            }
            else if (result.Data is not null && !result.Data.IsSuccess)
            {
                _logger.Warn($"MES 测试结果上传未通过：SN={request.ProductId}，ErrorCode={result.Data.ErrorCode}，ErrorInfo={result.Data.ErrorInfo}", LogSource, category: LogCategory.External);
            }
            // 逐次成功不再重记（传输层已落 HTTP 行）；只保留业务结论
            return result;
        }

        /// <inheritdoc />
        public async Task<bool> IsTestResultUploadedAsync(MesTestUploadRequest request, CancellationToken cancellationToken = default)
        {
            ApiResult<MesTestUploadResponse> result = await UploadTestResultAsync(request, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.Data?.IsSuccess ?? false;
        }

        #endregion

        #region 私有

        private Task<ApiResult<MesSendResponse>> PostSendValueAsync(
            MesApiSettings settings,
            string body,
            string? token,
            CancellationToken cancellationToken)
        {
            Dictionary<string, string> headers = [];
            if (!string.IsNullOrEmpty(token))
            {
                headers[TokenHeaderName] = token;
            }
            if (!string.IsNullOrEmpty(settings.AppId))
            {
                headers[AppIdHeaderName] = settings.AppId;
            }

            return _executor.SendAsync<MesSendResponse>(
                new IntegrationHttpCall(
                    "Mes",
                    "SendValue",
                    HttpMethod.Post,
                    settings.SendValuesUrl,
                    body,
                    headers,
                    settings.TimeoutSeconds),
                response => response.Success,
                response => response.Message,
                cancellationToken);
        }

        /// <summary>
        /// 获取 MES Token。凭据以查询串附加，日志中只记录不含查询串的地址。
        /// </summary>
        private async Task<TokenInfo> FetchTokenAsync(CancellationToken cancellationToken)
        {
            MesApiSettings settings = _config.Get<MesApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.TokenUrl))
            {
                _logger.Error("MesApi.json 中 TokenUrl 未配置，无法获取 Token", LogSource, category: LogCategory.Config);
                return default;
            }

            string url = BuildTokenUrl(settings);

            ApiResult<MesTokenResponse> result = await _executor.SendAsync<MesTokenResponse>(
                new IntegrationHttpCall(
                    "Mes",
                    "Token",
                    HttpMethod.Get,
                    url,
                    TimeoutSeconds: settings.TimeoutSeconds),
                response => response.Success,
                response => response.Message,
                cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess || result.Data?.Data is null)
            {
                _logger.Error(
                    $"获取 MES Token 失败：{WebApiHttp.DescribeUrl(settings.TokenUrl)}，{result.Message}",
                    result.Exception,
                    LogSource,
                    category: LogCategory.External);
                return default;
            }

            _logger.Info($"已获取 MES Token，有效期 {result.Data.Data.Expire} 秒", LogSource, category: LogCategory.External);
            return new TokenInfo(result.Data.Data.Token, result.Data.Data.Expire);
        }

        private static string BuildTokenUrl(MesApiSettings settings)
        {
            if (string.IsNullOrEmpty(settings.ClientId) && string.IsNullOrEmpty(settings.ClientSecret))
            {
                return settings.TokenUrl;
            }

            List<string> query = [];
            if (!string.IsNullOrEmpty(settings.ClientId))
            {
                query.Add($"clientId={Uri.EscapeDataString(settings.ClientId)}");
            }
            if (!string.IsNullOrEmpty(settings.ClientSecret))
            {
                query.Add($"clientSecret={Uri.EscapeDataString(settings.ClientSecret)}");
            }

            string separator = settings.TokenUrl.Contains('?') ? "&" : "?";
            return $"{settings.TokenUrl}{separator}{string.Join("&", query)}";
        }

        private static string BuildTestPermitUrl(string baseUrl, MesTestPermitRequest request)
        {
            string separator = baseUrl.Contains('?') ? "&" : "?";
            return $"{baseUrl}{separator}RequestKey={Uri.EscapeDataString(WebApiJson.Serialize(request))}";
        }

        #endregion
    }
}
