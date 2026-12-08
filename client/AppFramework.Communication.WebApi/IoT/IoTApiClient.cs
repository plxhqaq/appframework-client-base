using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.IoT.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;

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

        public IoTApiClient(HttpClient httpClient, IConfigManager config, IAppLogger logger)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _executor = new IntegrationHttpExecutor(_httpClient);
        }

        #region 异步

        /// <inheritdoc />
        public Task<ApiResult<IoTResponse>> SendMonitorAsync(IoTMonitorRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return PostAsync(
                settings => settings.MonitorUrl,
                "MonitorUrl",
                request,
                $"设备={request.DeviceEnCode}",
                cancellationToken);
        }

        /// <inheritdoc />
        public Task<ApiResult<IoTResponse>> SendMonitorAsync(
            string deviceEnCode,
            string alarmMessages,
            IEnumerable<IoTParameter>? updateParams = null,
            CancellationToken cancellationToken = default)
        {
            return SendMonitorAsync(new IoTMonitorRequest
            {
                DeviceEnCode = deviceEnCode,
                AlarmMessages = alarmMessages,
                UpdateParams = updateParams is null ? [] : [.. updateParams]
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<ApiResult<IoTResponse>> SendDataCollectAsync(IoTDataCollectRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return PostAsync(
                settings => settings.DataCollectUrl,
                "DataCollectUrl",
                request,
                $"SFC={request.Sfc}",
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
            }, cancellationToken);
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
            }
            else if (result.Data is not null && result.Data.Code != SuccessCode)
            {
                // code 的含义由平台约定，此处不据此判定失败，仅提示以便排查
                _logger.Warn(string.Format(LanguageManager.Instance["API_IoTAccepted"], result.Data.Code, describe, result.Data.Message), LogSource, category: LogCategory.External);
            }
            // 逐次成功不再重记（传输层已落 HTTP 行）；只保留业务结论
            return result;
        }

        #endregion
    }
}
