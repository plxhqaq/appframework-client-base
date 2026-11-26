using System.Diagnostics;
using System.Text.Json;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.WebApi.Common
{
    /// <summary>
    /// 原始 HTTP 响应。<see cref="StatusCode"/> 为 0 表示未收到响应。
    /// </summary>
    /// <param name="StatusCode">HTTP 状态码，0 表示传输失败</param>
    /// <param name="Body">原始响应体</param>
    /// <param name="Error">传输层异常</param>
    internal readonly record struct RawHttpResponse(int StatusCode, string? Body, Exception? Error);

    /// <summary>
    /// HTTP 调用的公共逻辑：超时控制、原始响应读取、强类型解析与结果归一化。
    /// 一律以字符串读取响应体后自行解析，不依赖内容类型协商——
    /// 现场服务端返回的 Content-Type 并不总是 application/json。
    /// </summary>
    internal static class WebApiHttp
    {
        /// <summary>日志来源标识：所有外部 HTTP 调用共用，便于单一维度检索</summary>
        public const string LogSource = "Http";

        /// <summary>
        /// 可接受的响应类型。现场服务端返回的 Content-Type 不统一，此处保持宽容。
        /// </summary>
        private static readonly string[] AcceptedMediaTypes =
        [
            "application/json",
            "text/json",
            "text/plain",
            "*/*"
        ];

        /// <summary>
        /// 发送请求并读取原始响应。超时由 <paramref name="timeout"/> 控制，
        /// 调用方主动取消时抛出 <see cref="OperationCanceledException"/>，超时则归入传输失败。
        /// </summary>
        public static async Task<RawHttpResponse> SendAsync(
            HttpClient httpClient,
            HttpRequestMessage request,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            // 现场服务端返回的 Content-Type 并不总是 application/json，
            // 因此放宽 Accept 并按字符串读取响应体，不依赖内容类型协商
            if (request.Headers.Accept.Count == 0)
            {
                foreach (string mediaType in AcceptedMediaTypes)
                {
                    request.Headers.TryAddWithoutValidation("Accept", mediaType);
                }
            }

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout > TimeSpan.Zero)
            {
                timeoutCts.CancelAfter(timeout);
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                using HttpResponseMessage response = await httpClient
                    .SendAsync(request, timeoutCts.Token)
                    .ConfigureAwait(false);
                string body = await response.Content
                    .ReadAsStringAsync(timeoutCts.Token)
                    .ConfigureAwait(false);

                // 传输层是「接口调用成败」的唯一记录点：业务层不再重复记逐次成功
                ReportOutcome(request, (int)response.StatusCode, stopwatch.Elapsed);
                return new RawHttpResponse((int)response.StatusCode, body, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 调用方主动取消，交由调用方处理
                throw;
            }
            catch (Exception ex)
            {
                // 超时与网络异常统一归入传输失败，不向上抛出
                AppLogger.Error(
                    $"HTTP {request.Method.Method} {DescribeUrl(request.RequestUri?.ToString())} → 传输失败：{DescribeTransportError(ex)}"
                    + $"（{(int)stopwatch.Elapsed.TotalMilliseconds}ms）",
                    ex,
                    LogSource,
                    category: LogCategory.External);
                return new RawHttpResponse(0, null, ex);
            }
        }

        /// <summary>
        /// 落一条传输层结果：2xx 属诊断细节（Debug），非 2xx 至少是降级（Warning）。
        /// </summary>
        private static void ReportOutcome(HttpRequestMessage request, int statusCode, TimeSpan elapsed)
        {
            string message =
                $"HTTP {request.Method.Method} {DescribeUrl(request.RequestUri?.ToString())} → {statusCode}（{(int)elapsed.TotalMilliseconds}ms）";

            if (statusCode is >= 200 and <= 299)
            {
                AppLogger.Debug(message, LogSource, category: LogCategory.External);
            }
            else
            {
                AppLogger.Warn(message, LogSource, category: LogCategory.External);
            }
        }

        /// <summary>
        /// 将原始响应归一化为 <see cref="ApiResult{T}"/>
        /// </summary>
        /// <typeparam name="T">响应数据类型</typeparam>
        /// <param name="raw">原始响应</param>
        /// <param name="isBusinessSuccess">业务成功判定，为空时只按 HTTP 状态码判定</param>
        /// <param name="businessMessage">从响应中提取提示信息，可为空</param>
        public static ApiResult<T> ToResult<T>(
            RawHttpResponse raw,
            Func<T, bool>? isBusinessSuccess = null,
            Func<T, string?>? businessMessage = null)
        {
            if (raw.Error is not null)
            {
                return ApiResult<T>.Fail(DescribeTransportError(raw.Error), exception: raw.Error);
            }

            T? data = default;
            if (!string.IsNullOrWhiteSpace(raw.Body))
            {
                try
                {
                    data = JsonSerializer.Deserialize<T>(raw.Body, WebApiJson.Options);
                }
                catch (JsonException ex)
                {
                    return ApiResult<T>.Fail($"响应解析失败：{ex.Message}", raw.StatusCode, ex, raw.Body);
                }
            }

            if (data is null)
            {
                return ApiResult<T>.Fail("接口未返回可解析的数据", raw.StatusCode, null, raw.Body);
            }

            bool httpSucceeded = raw.StatusCode is >= 200 and <= 299;
            bool businessSucceeded = isBusinessSuccess?.Invoke(data) ?? true;
            string? message = businessMessage?.Invoke(data);

            return httpSucceeded && businessSucceeded
                ? ApiResult<T>.Ok(data, raw.StatusCode, raw.Body, message)
                : ApiResult<T>.Fail(
                    string.IsNullOrWhiteSpace(message) ? $"接口返回失败（HTTP {raw.StatusCode}）" : message,
                    raw.StatusCode,
                    null,
                    raw.Body,
                    data);
        }

        /// <summary>
        /// 将传输异常翻译为可读的失败原因
        /// </summary>
        public static string DescribeTransportError(Exception exception)
        {
            return exception switch
            {
                TaskCanceledException => "请求超时",
                HttpRequestException httpException => $"网络请求失败：{httpException.Message}",
                _ => $"请求异常：{exception.Message}"
            };
        }

        /// <summary>
        /// 去掉查询串后返回可读的地址，避免把 URL 中携带的凭据写入日志
        /// </summary>
        public static string DescribeUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return "(未配置)";
            }
            int queryIndex = url.IndexOf('?');
            return queryIndex >= 0 ? url[..queryIndex] : url;
        }

        /// <summary>
        /// 校验并返回可用的超时时长
        /// </summary>
        public static TimeSpan ResolveTimeout(int timeoutSeconds)
        {
            return TimeSpan.FromSeconds(timeoutSeconds > 0 ? timeoutSeconds : 30);
        }
    }
}
