using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Mes.Models
{
    /// <summary>
    /// MES 过站数据上报响应
    /// </summary>
    public sealed class MesSendResponse
    {
        /// <summary>
        /// 业务是否成功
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
        /// 业务数据，MES 此接口返回受影响条数
        /// </summary>
        [JsonPropertyName("data")]
        public int Data { get; set; }
    }
}
