using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.IoT.Models
{
    /// <summary>
    /// IoT 接口响应。监控上报与数据采集两个接口的响应结构一致，故共用此模型。
    /// </summary>
    public sealed class IoTResponse
    {
        /// <summary>
        /// 状态码
        /// </summary>
        [JsonPropertyName("code")]
        public int Code { get; set; }

        /// <summary>
        /// 返回信息
        /// </summary>
        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;
    }
}
