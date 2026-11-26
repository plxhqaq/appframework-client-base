namespace AppFramework.Communication.WebApi.Common
{
    /// <summary>
    /// 统一的接口调用结果。同时携带强类型数据与原始响应体，
    /// 因此无需再区分「返回模型」与「返回 json 字符串」两套方法。
    /// </summary>
    /// <typeparam name="T">响应数据类型</typeparam>
    public sealed class ApiResult<T>
    {
        /// <summary>
        /// 调用是否成功：收到 HTTP 2xx、响应可解析且业务判定通过
        /// </summary>
        public bool IsSuccess { get; init; }

        /// <summary>
        /// HTTP 状态码。0 表示未收到响应（网络异常、超时等）
        /// </summary>
        public int StatusCode { get; init; }

        /// <summary>
        /// 失败原因，或接口自身返回的提示信息
        /// </summary>
        public string? Message { get; init; }

        /// <summary>
        /// 传输层异常。业务判定失败时为 null
        /// </summary>
        public Exception? Exception { get; init; }

        /// <summary>
        /// 强类型响应数据。未返回或解析失败时为 null
        /// </summary>
        public T? Data { get; init; }

        /// <summary>
        /// 原始响应体，便于排查问题或二次解析
        /// </summary>
        public string? RawJson { get; init; }

        /// <summary>
        /// 是否收到了 HTTP 响应。用于区分「网络不通」与「接口返回了失败」，
        /// 只有后者才值得怀疑 Token 过期并重试。
        /// </summary>
        public bool HasResponse => StatusCode != 0;

        /// <summary>
        /// 请求是否已缓存到磁盘（网络失败时缓存，后续可通过 Flush 方法重发）
        /// </summary>
        public bool IsCached { get; init; }

        public static ApiResult<T> Ok(T? data, int statusCode, string? rawJson = null, string? message = null)
        {
            return new ApiResult<T>
            {
                IsSuccess = true,
                StatusCode = statusCode,
                Data = data,
                RawJson = rawJson,
                Message = message
            };
        }

        public static ApiResult<T> Fail(
            string message,
            int statusCode = 0,
            Exception? exception = null,
            string? rawJson = null,
            T? data = default)
        {
            return new ApiResult<T>
            {
                IsSuccess = false,
                StatusCode = statusCode,
                Message = message,
                Exception = exception,
                RawJson = rawJson,
                Data = data
            };
        }

        public static ApiResult<T> Cached(string message)
        {
            return new ApiResult<T>
            {
                IsSuccess = false,
                IsCached = true,
                Message = message
            };
        }
    }
}
