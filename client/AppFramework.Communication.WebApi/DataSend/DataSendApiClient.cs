using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.DataSend.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.WebApi.DataSend
{
    /// <summary>
    /// 基于 HttpClient 的数采接口实现。
    /// 接口地址与超时均来自配置系统，修改 DataSendApi.json 后下次调用即生效，无需重启。
    /// </summary>
    public sealed class DataSendApiClient : IDataSendApiClient
    {
        /// <summary>
        /// 日志来源标识
        /// </summary>
        public const string LogSource = "DataSendApi";

        /// <summary>
        /// 该平台以此业务状态码表示成功
        /// </summary>
        private const int SuccessStatusCode = 200;

        private const string TokenHeaderName = "token";

        private readonly HttpClient _httpClient;
        private readonly IConfigManager _config;
        private readonly IAppLogger _logger;
        private readonly TokenManager _tokens;
        private readonly IntegrationHttpExecutor _executor;

        public DataSendApiClient(HttpClient httpClient, IConfigManager config, IAppLogger logger)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _tokens = new TokenManager(FetchTokenAsync);
            _executor = new IntegrationHttpExecutor(_httpClient);
        }

        #region 异步

        /// <inheritdoc />
        public Task<ApiResult<DataSendResponse>> SendValueAsync(DataSendValue value, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(value);
            return SendValuesAsync([value], cancellationToken);
        }

        /// <inheritdoc />
        public async Task<ApiResult<DataSendResponse>> SendValuesAsync(IReadOnlyList<DataSendValue> values, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (values.Count == 0)
            {
                return ApiResult<DataSendResponse>.Fail(LanguageManager.Instance["API_DataSendEmpty"]);
            }

            DataSendApiSettings settings = _config.Get<DataSendApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.DataUrl))
            {
                _logger.Error(LanguageManager.Instance["API_DataUrlNotConfigured"], LogSource, category: LogCategory.Config);
                return ApiResult<DataSendResponse>.Fail(LanguageManager.Instance["API_DataUrlEmpty"]);
            }

            string body = WebApiJson.Serialize(values);
            ApiResult<DataSendResponse> result = await PostAsync(settings, body, await _tokens
                .GetAsync(cancellationToken)
                .ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

            // 收到了响应但业务失败，怀疑 Token 过期，刷新后重试一次；
            // 网络不通时重试没有意义，因此仅在 HasResponse 时才重试
            if (result.HasResponse && !result.IsSuccess)
            {
                _logger.Warn(string.Format(LanguageManager.Instance["API_DataSendHttpFail"], result.StatusCode, result.Message), LogSource, category: LogCategory.External);
                _tokens.Invalidate();
                result = await PostAsync(settings, body, await _tokens
                    .GetAsync(cancellationToken)
                    .ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            }

            // 逐次成功不在业务层重记：传输层已落「HTTP POST … → 200（ms）」
            if (!result.IsSuccess)
            {
                _logger.Error(string.Format(LanguageManager.Instance["API_DataSendFail"], values.Count, result.Message), result.Exception, LogSource, category: LogCategory.External);
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<bool> RefreshTokenAsync(CancellationToken cancellationToken = default)
        {
            _tokens.Invalidate();
            return !string.IsNullOrEmpty(await _tokens.GetAsync(cancellationToken).ConfigureAwait(false));
        }

        #endregion

        #region 私有

        private Task<ApiResult<DataSendResponse>> PostAsync(
            DataSendApiSettings settings,
            string body,
            string? token,
            CancellationToken cancellationToken)
        {
            Dictionary<string, string> headers = [];
            if (!string.IsNullOrEmpty(token))
            {
                headers[TokenHeaderName] = token;
            }

            return _executor.SendAsync<DataSendResponse>(
                new IntegrationHttpCall(
                    "DataSend",
                    "SendValue",
                    HttpMethod.Post,
                    settings.DataUrl,
                    body,
                    headers,
                    settings.TimeoutSeconds),
                response => response.StatusCode == SuccessStatusCode,
                response => string.IsNullOrWhiteSpace(response.Message) ? response.StatusDescription : response.Message,
                cancellationToken);
        }

        /// <summary>
        /// 获取数采 Token
        /// </summary>
        private async Task<TokenInfo> FetchTokenAsync(CancellationToken cancellationToken)
        {
            DataSendApiSettings settings = _config.Get<DataSendApiSettings>();
            if (string.IsNullOrWhiteSpace(settings.TokenUrl))
            {
                _logger.Error(LanguageManager.Instance["API_DataTokenUrlNotConfigured"], LogSource, category: LogCategory.Config);
                return default;
            }

            ApiResult<DataSendTokenResponse> result = await _executor.SendAsync<DataSendTokenResponse>(
                new IntegrationHttpCall(
                    "DataSend",
                    "Token",
                    HttpMethod.Get,
                    settings.TokenUrl,
                    TimeoutSeconds: settings.TimeoutSeconds),
                response => response.Success,
                response => string.IsNullOrWhiteSpace(response.Message) ? response.StatusDescription : response.Message,
                cancellationToken).ConfigureAwait(false);

            if (!result.IsSuccess || result.Data?.Data is null)
            {
                _logger.Error(
                    string.Format(LanguageManager.Instance["API_DataTokenFailed"], WebApiHttp.DescribeUrl(settings.TokenUrl), result.Message),
                    result.Exception,
                    LogSource,
                    category: LogCategory.External);
                return default;
            }

            _logger.Info(string.Format(LanguageManager.Instance["API_DataTokenObtained"], result.Data.Data.Expire), LogSource, category: LogCategory.External);
            return new TokenInfo(result.Data.Data.Token, result.Data.Data.Expire);
        }

        #endregion
    }
}
