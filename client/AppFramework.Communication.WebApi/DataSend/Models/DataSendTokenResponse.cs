using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.DataSend.Models
{
    /// <summary>
    /// 数采 Token 接口响应
    /// </summary>
    public sealed class DataSendTokenResponse
    {
        /// <summary>
        /// 是否获取成功
        /// </summary>
        [JsonPropertyName("SUCCESS")]
        public bool Success { get; set; }

        /// <summary>
        /// 提示信息
        /// </summary>
        [JsonPropertyName("MESSAGE")]
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// 业务状态码
        /// </summary>
        [JsonPropertyName("STATUSCODE")]
        public int StatusCode { get; set; } = -1;

        /// <summary>
        /// 状态描述
        /// </summary>
        [JsonPropertyName("STATUSDESCRIPTION")]
        public string StatusDescription { get; set; } = string.Empty;

        /// <summary>
        /// Token 数据
        /// </summary>
        [JsonPropertyName("DATA")]
        public DataSendTokenData? Data { get; set; }
    }

    /// <summary>
    /// 数采 Token 数据
    /// </summary>
    public sealed class DataSendTokenData
    {
        /// <summary>
        /// Token 值
        /// </summary>
        [JsonPropertyName("TOKEN")]
        public string Token { get; set; } = string.Empty;

        /// <summary>
        /// 有效期（秒）
        /// </summary>
        [JsonPropertyName("EXPIRE")]
        public int Expire { get; set; }
    }
}
