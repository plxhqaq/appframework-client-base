using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.IoT.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Service.Cache;

namespace AppFramework.Communication.WebApi.IoT
{
    /// <summary>
    /// 基于 HttpClient 的 IoT 平台接口实现。
    /// 接口地址与超时均来自配置系统，修改 IoTApi.json 后下次调用即生效，无需重启。
    /// </summary>
    public sealed class IoTApiClient : IIoTApiClient
    {
        /// <summary>
        /// 日志来源标识
        /// </summary>
        public const string LogSource = "IoTApi";

        /// <summary>
        /// IoT 平台以此状态码表示成功，仅用于日志提示，不参与 IsSuccess 判定
        /// </summary>
        private const int SuccessCode = 200;

        private readonly HttpClient _httpClient;
        private readonly IConfigManager _config;
        private readonly IAppLogger _logger;
        private readonly IntegrationHttpExecutor _executor;
        private readonly IDiskCacheService _diskCache;

        private const string CacheCategoryMonitor = "IoTMonitor";
        private const string CacheCategoryDataCollect = "IoTDataCollect";

        public IoTApiClient(HttpClient httpClient, IConfigManager config, IAppLogger logger, IDiskCacheService diskCache)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _diskCache = diskCache ?? throw new ArgumentNullException(nameof(diskCache));
            _executor = new IntegrationHttpExecutor(_httpClient);
        }

        #region 异步

        /// <inheritdoc />
        public Task<ApiResult<IoTResponse>> SendMonitorAsync(IoTMonitorRequest request, bool enableCacheRetry = false, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return PostAsync(
                settings => settings.MonitorUrl,
                "MonitorUrl",
                request,
                $"设备={request.DeviceEnCode}",
                CacheCategoryMonitor,
                enableCacheRetry,
                cancellationToken);
        }

        /// <inheritdoc />
        public Task<ApiResult<IoTResponse>> SendMonitorAsync(
            string deviceEnCode,
            string alarmMessages,
            IEnumerable<IoTParameter>? updateParams = null,
            bool enableCacheRetry = false,
            CancellationToken cancellationToken = default)
        {
            return SendMonitorAsync(new IoTMonitorRequest
            {
                DeviceEnCode = deviceEnCode,
                AlarmMessages = alarmMessages,
                UpdateParams = updateParams is null ? [] : [.. updateParams]
            }, enableCacheRetry, cancellationToken);
        }

        /// <inheritdoc />
        public Task<ApiResult<IoTResponse>> SendDataCollectAsync(IoTDataCollectRequest request, bool enableCacheRetry = false, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return PostAsync(
                settings => settings.DataCollectUrl,
                "DataCollectUrl",
                request,
                $"SFC={request.Sfc}",
                CacheCategoryDataCollect,
                enableCacheRetry,
                cancellationToken);
        }

        /// <inheritdoc />
        public Task<ApiResult<IoTResponse>> SendDataCollectAsync(
            string site,
            string activityId,
            string resource,
            string dcGroupRevision,
            string sfc,
            bool isOk,
            IEnumerable<IoTParameter>? parametricDataArray = null,
            bool enableCacheRetry = false,
            CancellationToken cancellationToken = default)
        {
            return SendDataCollectAsync(new IoTDataCollectRequest
            {
                Site = site,
                ActivityId = activityId,
                Resource = resource,
                DcGroupRevision = dcGroupRevision,
                Sfc = sfc,
                IsOk = isOk,
                ParametricDataArray = parametricDataArray is null ? [] : [.. parametricDataArray]
            }, enableCacheRetry, cancellationToken);
        }

        #endregion

        #region 缓存重发

        /// <inheritdoc />
        public async Task<int> FlushMonitorCacheAsync(CancellationToken cancellationToken = default)
        {
            return await FlushCategoryAsync(CacheCategoryMonitor, settings => settings.MonitorUrl, "MonitorUrl", cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> FlushDataCollectCacheAsync(CancellationToken cancellationToken = default)
        {
            return await FlushCategoryAsync(CacheCategoryDataCollect, settings => settings.DataCollectUrl, "DataCollectUrl", cancellationToken).ConfigureAwait(false);
        }

        #endregion

        #region 私有

        /// <summary>
        /// 两个上报接口的公共流程：读取配置、校验地址、POST json、归一化结果并记录日志
        /// </summary>
        private async Task<ApiResult<IoTResponse>> PostAsync<TRequest>(
            Func<IoTApiSettings, string> urlSelector,
            string urlSettingName,
            TRequest payload,
            string describe,
            string cacheCategory,
            bool enableCacheRetry,
            CancellationToken cancellationToken)
        {
            IoTApiSettings settings = _config.Get<IoTApiSettings>();
            string? url = urlSelector(settings);
            if (string.IsNullOrWhiteSpace(url))
            {
                _logger.Error(string.Format(LanguageManager.Instance["API_IoTNotConfigured"], urlSettingName), LogSource, category: LogCategory.Config);
                return ApiResult<IoTResponse>.Fail(string.Format(LanguageManager.Instance["API_IoTNotConfiguredFail"], urlSettingName));
            }

            string body = WebApiJson.Serialize(payload);

            ApiResult<IoTResponse> result = await _executor.SendAsync<IoTResponse>(
                new IntegrationHttpCall(
                    "IoT",
                    urlSettingName,
                    HttpMethod.Post,
                    url,
                    body,
                    TimeoutSeconds: settings.TimeoutSeconds),
                isBusinessSuccess: null,
                businessMessage: response => response.Message,
                cancellationToken).ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                _logger.Error(string.Format(LanguageManager.Instance["API_IoTReportFail"], describe, result.Message), result.Exception, LogSource, category: LogCategory.External);
                if (enableCacheRetry)
                {
                    TryCacheRequest(cacheCategory, body);
                    return ApiResult<IoTResponse>.Cached(string.Format(LanguageManager.Instance["API_IoTCached"], result.Message));
                }
            }
            else if (result.Data is not null && result.Data.Code != SuccessCode)
            {
                // code 的含义由平台约定，此处不据此判定失败，仅提示以便排查
                _logger.Warn(string.Format(LanguageManager.Instance["API_IoTAccepted"], result.Data.Code, describe, result.Data.Message), LogSource, category: LogCategory.External);
            }
            // 逐次成功不再重记（传输层已落 HTTP 行）；只保留业务结论
            return result;
        }

        private async Task<int> FlushCategoryAsync(
            string category,
            Func<IoTApiSettings, string> urlSelector,
            string urlSettingName,
            CancellationToken cancellationToken)
        {
            List<DiskCacheItem> items = _diskCache.LoadAll(category);
            if (items.Count == 0)
            {
                return 0;
            }

            IoTApiSettings settings = _config.Get<IoTApiSettings>();
            string? url = urlSelector(settings);
            if (string.IsNullOrWhiteSpace(url))
            {
                _logger.Error(string.Format(LanguageManager.Instance["API_IoTCacheRefreshFail"], urlSettingName), LogSource, category: LogCategory.Config);
                return 0;
            }

            _logger.Info(string.Format(LanguageManager.Instance["API_IoTCacheStart"], category, items.Count), LogSource, category: LogCategory.External);
            int successCount = 0;

            foreach (DiskCacheItem item in items)
            {
                try
                {
                    ApiResult<IoTResponse> result = await _executor.SendAsync<IoTResponse>(
                        new IntegrationHttpCall(
                            "IoT",
                            $"{urlSettingName}Cache",
                            HttpMethod.Post,
                            url,
                            item.PayloadJson,
                            TimeoutSeconds: settings.TimeoutSeconds),
                        isBusinessSuccess: null,
                        businessMessage: response => response.Message,
                        cancellationToken).ConfigureAwait(false);
                    if (result.IsSuccess)
                    {
                        _diskCache.Delete(category, item.FileName);
                        successCount++;
                    }
                    else
                    {
                        _logger.Error(string.Format(LanguageManager.Instance["API_IoTCacheResendFail"], result.Message), result.Exception, LogSource, category: LogCategory.External);
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error(string.Format(LanguageManager.Instance["API_IoTCacheResendEx"], ex.Message), ex, LogSource, category: LogCategory.External);
                    break;
                }
            }

            _logger.Info(string.Format(LanguageManager.Instance["API_IoTCacheComplete"], category, successCount, items.Count), LogSource, category: LogCategory.External);
            return successCount;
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
                _logger.Info(string.Format(LanguageManager.Instance["API_IoTCachedToDisk"], category, fileName), LogSource, category: LogCategory.External);
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["API_IoTCacheToDiskFail"], ex.Message), ex, LogSource, category: LogCategory.External);
            }
        }

        #endregion
    }
}
