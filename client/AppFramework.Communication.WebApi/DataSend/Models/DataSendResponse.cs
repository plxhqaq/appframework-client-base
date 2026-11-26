using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.DataSend.Models
{
    /// <summary>
    /// 数采数据上报响应
    /// </summary>
    public sealed class DataSendResponse
    {
        /// <summary>
        /// 提示信息
        /// </summary>
        [JsonPropertyName("MESSAGE")]
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// 业务状态码，200 表示成功
        /// </summary>
        [JsonPropertyName("STATUSCODE")]
        public int StatusCode { get; set; } = -1;

        /// <summary>
        /// 状态描述
        /// </summary>
        [JsonPropertyName("STATUSDESCRIPTION")]
        public string StatusDescription { get; set; } = string.Empty;
    }
}
