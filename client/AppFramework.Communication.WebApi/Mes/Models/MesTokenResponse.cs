using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Mes.Models
{
    /// <summary>
    /// MES Token 接口响应
    /// </summary>
    public sealed class MesTokenResponse
    {
        /// <summary>
        /// 是否获取成功
        /// </summary>
        [JsonPropertyName("success")]
        public bool Success { get; set; }

        /// <summary>
        /// 提示信息
        /// </summary>
        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// 详细信息
        /// </summary>
        [JsonPropertyName("detailMsg")]
        public string DetailMessage { get; set; } = string.Empty;

        /// <summary>
        /// 是否需要在前端展示提示信息
        /// </summary>
        [JsonPropertyName("show")]
        public bool Show { get; set; }

        /// <summary>
        /// 业务状态码
        /// </summary>
        [JsonPropertyName("code")]
        public int Code { get; set; }

        /// <summary>
        /// Token 数据
        /// </summary>
        [JsonPropertyName("data")]
        public MesTokenData? Data { get; set; }
    }

    /// <summary>
    /// MES Token 数据
    /// </summary>
    public sealed class MesTokenData
    {
        /// <summary>
        /// Token 值
        /// </summary>
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;

        /// <summary>
        /// 有效期（秒）
        /// </summary>
        [JsonPropertyName("expire")]
        public int Expire { get; set; }
    }
}
