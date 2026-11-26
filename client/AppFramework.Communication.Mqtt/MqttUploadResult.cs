using AppFramework.Core.Internationalization;

namespace AppFramework.Communication.Mqtt
{
    /// <summary>
    /// MQTT 上传操作结果。
    /// </summary>
    public sealed class MqttUploadResult
    {
        /// <summary>
        /// 操作是否成功
        /// </summary>
        public bool IsSuccess { get; init; }

        /// <summary>
        /// 结果消息描述
        /// </summary>
        public string Message { get; init; } = string.Empty;

        /// <summary>
        /// 异常信息（操作失败时携带）
        /// </summary>
        public Exception? Exception { get; init; }

        /// <summary>
        /// 已发送的 JSON 报文内容（调试用）
        /// </summary>
        public string PayloadJson { get; init; } = string.Empty;

        /// <summary>
        /// 数据是否已缓存到磁盘（连接断开时缓存，恢复后自动重发）
        /// </summary>
        public bool IsCached { get; init; }

        /// <summary>
        /// 快速构造成功结果
        /// </summary>
        public static MqttUploadResult Success(string? message = null, string payloadJson = "")
        {
            return new MqttUploadResult
            {
                IsSuccess = true,
                Message = message ?? LanguageManager.Instance["MQTT_UploadSuccess"],
                PayloadJson = payloadJson
            };
        }

        /// <summary>
        /// 快速构造失败结果
        /// </summary>
        public static MqttUploadResult Fail(string message, Exception? exception = null, string payloadJson = "")
        {
            return new MqttUploadResult
            {
                IsSuccess = false,
                Message = message,
                Exception = exception,
                PayloadJson = payloadJson
            };
        }

        /// <summary>
        /// 快速构造已缓存结果（连接断开时数据已缓存到磁盘，待恢复后自动重发）
        /// </summary>
        public static MqttUploadResult Cached(string message, string payloadJson = "")
        {
            return new MqttUploadResult
            {
                IsSuccess = false,
                IsCached = true,
                Message = message,
                PayloadJson = payloadJson
            };
        }
    }
}
