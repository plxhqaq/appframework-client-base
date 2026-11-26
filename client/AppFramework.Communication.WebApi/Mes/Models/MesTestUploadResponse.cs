using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Mes.Models
{
    /// <summary>
    /// MES 装备测试结果上传响应。
    /// 示例：{"UploadResult":"true","ErrorCode":"0","ErrorInfo":"上传成功","DateTime":"2022/4/1 11:54:22"}
    /// </summary>
    public sealed class MesTestUploadResponse
    {
        /// <summary>
        /// 上传结果（"true" / "false"）
        /// </summary>
        [JsonPropertyName("UploadResult")]
        public string UploadResult { get; set; } = string.Empty;

        /// <summary>
        /// 错误码（"0" 为成功）
        /// </summary>
        [JsonPropertyName("ErrorCode")]
        public string ErrorCode { get; set; } = string.Empty;

        /// <summary>
        /// 错误信息
        /// </summary>
        [JsonPropertyName("ErrorInfo")]
        public string ErrorInfo { get; set; } = string.Empty;

        /// <summary>
        /// 服务端时间
        /// </summary>
        [JsonPropertyName("DateTime")]
        public string RecordTime { get; set; } = string.Empty;

        /// <summary>
        /// 上传结果的布尔形式。<see cref="UploadResult"/> 无法解析为布尔时视为失败。
        /// </summary>
        [JsonIgnore]
        public bool IsSuccess => bool.TryParse(UploadResult, out bool value) && value;
    }
}
