using System.Text;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.Mes.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Service.Cache;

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

        private const string JsonMediaType = "application/json";
        private const string TokenHeaderName = "token";
        private const string AppIdHeaderName = "appid";

        private readonly HttpClient _httpClient;
        private readonly IConfigManager _config;
        private readonly IAppLogger _logger;
        private readonly TokenManager _tokens;
        private readonly IDiskCacheService _diskCache;

        private const string CacheCategorySendValue = "MesSendValue";
        private const string CacheCategoryUploadTest = "MesUploadTest";

        public MesApiClient(HttpClient httpClient, IConfigManager config, IAppLogger logger, IDiskCacheService diskCache)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _diskCache = diskCache ?? throw new ArgumentNullException(nameof(diskCache));
            _tokens = new TokenManager(FetchTokenAsync);
        }

        #region 异步

        /// <inheritdoc />
        public async Task<ApiResult<MesSendResponse>> SendValueAsync(MesSendValue value, bool enableCacheRetry = false, CancellationToken cancellationToken = default)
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
            // 这里只说业务结论（失败/缓存），避免一次调用两条日志
            if (!result.IsSuccess)
            {
                _logger.Error($"MES 上报失败：SN={value.SnNo}，{result.Message}", result.Exception, LogSource, category: LogCategory.External);
                if (enableCacheRetry)
                {
                    TryCacheRequest(CacheCategorySendValue, body);
                    return ApiResult<MesSendResponse>.Cached($"MES 上报失败，已缓存待重发：{result.Message}");
                }
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<ApiResult<MesSendResponse>>> SendValuesAsync(IEnumerable<MesSendValue> values, bool enableCacheRetry = false, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(values);

            List<ApiResult<MesSendResponse>> results = [];
            foreach (MesSendValue value in values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await SendValueAsync(value, enableCacheRetry, cancellationToken).ConfigureAwait(false));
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
            using HttpRequestMessage httpRequest = new(HttpMethod.Get, url);

            RawHttpResponse raw = await WebApiHttp
                .SendAsync(_httpClient, httpRequest, WebApiHttp.ResolveTimeout(settings.TimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);

            ApiResult<MesTestPermitResponse> result = WebApiHttp.ToResult<MesTestPermitResponse>(
                raw,
                isBusinessSuccess: null,
                businessMessage: response => string.IsNullOrWhiteSpace(response.ErrorInfo) ? null : response.ErrorInfo);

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
        public async Task<ApiResult<MesTestUploadResponse>> UploadTestResultAsync(MesTestUploadRequest request, bool enableCacheRetry = false, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            MesApiSettings settings = _config.Get<MesApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.TestUploadUrl))
            {
                _logger.Error("MesApi.json 中 TestUploadUrl 未配置，无法上传测试结果", LogSource, category: LogCategory.Config);
                return ApiResult<MesTestUploadResponse>.Fail("TestUploadUrl 未配置");
            }

            string body = WebApiJson.Serialize(request);
            using HttpRequestMessage httpRequest = new(HttpMethod.Post, settings.TestUploadUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, JsonMediaType)
            };

            RawHttpResponse raw = await WebApiHttp
                .SendAsync(_httpClient, httpRequest, WebApiHttp.ResolveTimeout(settings.TimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);

            ApiResult<MesTestUploadResponse> result = WebApiHttp.ToResult<MesTestUploadResponse>(
                raw,
                isBusinessSuccess: null,
                businessMessage: response => string.IsNullOrWhiteSpace(response.ErrorInfo) ? null : response.ErrorInfo);

            if (!result.IsSuccess)
            {
                _logger.Error($"MES 测试结果上传失败：SN={request.ProductId}，{result.Message}", result.Exception, LogSource, category: LogCategory.External);
                if (enableCacheRetry)
                {
                    TryCacheRequest(CacheCategoryUploadTest, body);
                    return ApiResult<MesTestUploadResponse>.Cached($"MES 测试结果上传失败，已缓存待重发：{result.Message}");
                }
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

        #region 缓存重发

        /// <inheritdoc />
        public async Task<int> FlushSendValueCacheAsync(CancellationToken cancellationToken = default)
        {
            List<DiskCacheItem> items = _diskCache.LoadAll(CacheCategorySendValue);
            if (items.Count == 0)
            {
                return 0;
            }

            MesApiSettings settings = _config.Get<MesApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.SendValuesUrl))
            {
                _logger.Error("MesApi.json 中 SendValuesUrl 未配置，无法刷新缓存", LogSource, category: LogCategory.Config);
                return 0;
            }

            _logger.Info($"开始刷新 MES SendValue 缓存: {items.Count} 条", LogSource, category: LogCategory.External);
            string? token = await _tokens.GetAsync(cancellationToken).ConfigureAwait(false);
            int successCount = 0;

            foreach (DiskCacheItem item in items)
            {
                try
                {
                    ApiResult<MesSendResponse> result = await PostSendValueAsync(settings, item.PayloadJson, token, cancellationToken).ConfigureAwait(false);
                    if (result.IsSuccess)
                    {
                        _diskCache.Delete(CacheCategorySendValue, item.FileName);
                        successCount++;
                    }
                    else
                    {
                        _logger.Error($"缓存重发失败：{result.Message}", result.Exception, LogSource, category: LogCategory.External);
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error($"缓存重发异常：{ex.Message}", ex, LogSource, category: LogCategory.External);
                    break;
                }
            }

            _logger.Info($"MES SendValue 缓存刷新完成: 成功 {successCount}/{items.Count} 条", LogSource, category: LogCategory.External);
            return successCount;
        }

        /// <inheritdoc />
        public async Task<int> FlushUploadTestResultCacheAsync(CancellationToken cancellationToken = default)
        {
            List<DiskCacheItem> items = _diskCache.LoadAll(CacheCategoryUploadTest);
            if (items.Count == 0)
            {
                return 0;
            }

            MesApiSettings settings = _config.Get<MesApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.TestUploadUrl))
            {
                _logger.Error("MesApi.json 中 TestUploadUrl 未配置，无法刷新缓存", LogSource, category: LogCategory.Config);
                return 0;
            }

            _logger.Info($"开始刷新 MES UploadTestResult 缓存: {items.Count} 条", LogSource, category: LogCategory.External);
            int successCount = 0;

            foreach (DiskCacheItem item in items)
            {
                try
                {
                    using HttpRequestMessage httpRequest = new(HttpMethod.Post, settings.TestUploadUrl)
                    {
                        Content = new StringContent(item.PayloadJson, Encoding.UTF8, JsonMediaType)
                    };

                    RawHttpResponse raw = await WebApiHttp
                        .SendAsync(_httpClient, httpRequest, WebApiHttp.ResolveTimeout(settings.TimeoutSeconds), cancellationToken)
                        .ConfigureAwait(false);

                    ApiResult<MesTestUploadResponse> result = WebApiHttp.ToResult<MesTestUploadResponse>(
                        raw,
                        isBusinessSuccess: null,
                        businessMessage: response => string.IsNullOrWhiteSpace(response.ErrorInfo) ? null : response.ErrorInfo);

                    if (result.IsSuccess)
                    {
                        _diskCache.Delete(CacheCategoryUploadTest, item.FileName);
                        successCount++;
                    }
                    else
                    {
                        _logger.Error($"缓存重发失败：{result.Message}", result.Exception, LogSource, category: LogCategory.External);
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error($"缓存重发异常：{ex.Message}", ex, LogSource, category: LogCategory.External);
                    break;
                }
            }

            _logger.Info($"MES UploadTestResult 缓存刷新完成: 成功 {successCount}/{items.Count} 条", LogSource, category: LogCategory.External);
            return successCount;
        }

        #endregion

        #region 私有

        private async Task<ApiResult<MesSendResponse>> PostSendValueAsync(
            MesApiSettings settings,
            string body,
            string? token,
            CancellationToken cancellationToken)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, settings.SendValuesUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, JsonMediaType)
            };
            if (!string.IsNullOrEmpty(token))
            {
                request.Headers.TryAddWithoutValidation(TokenHeaderName, token);
            }
            if (!string.IsNullOrEmpty(settings.AppId))
            {
                request.Headers.TryAddWithoutValidation(AppIdHeaderName, settings.AppId);
            }

            RawHttpResponse raw = await WebApiHttp
                .SendAsync(_httpClient, request, WebApiHttp.ResolveTimeout(settings.TimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);

            return WebApiHttp.ToResult<MesSendResponse>(raw, response => response.Success, response => response.Message);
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
            using HttpRequestMessage request = new(HttpMethod.Get, url);

            RawHttpResponse raw = await WebApiHttp
                .SendAsync(_httpClient, request, WebApiHttp.ResolveTimeout(settings.TimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);

            ApiResult<MesTokenResponse> result = WebApiHttp.ToResult<MesTokenResponse>(raw, response => response.Success, response => response.Message);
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

        private void TryCacheRequest(string category, string body)
        {
            try
            {
                DiskCacheItem item = new()
                {
                    Category = category,
                    Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    PayloadJson = body
                };
                string? fileName = _diskCache.Save(item);
                _logger.Info($"请求已缓存到磁盘: category={category}, file={fileName}", LogSource, category: LogCategory.External);
            }
            catch (Exception ex)
            {
                _logger.Error($"缓存请求到磁盘失败: {ex.Message}", ex, LogSource, category: LogCategory.External);
            }
        }

        #endregion
    }
}
