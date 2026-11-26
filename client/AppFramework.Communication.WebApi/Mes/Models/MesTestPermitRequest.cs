using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Mes.Models
{
    /// <summary>
    /// MES 过漏站校验请求
    /// </summary>
    public sealed class MesTestPermitRequest
    {
        /// <summary>
        /// 产品编号（SN）
        /// </summary>
        [JsonPropertyName("productid")]
        public string ProductId { get; set; } = string.Empty;

        /// <summary>
        /// 机器编号（电脑名称）
        /// </summary>
        [JsonPropertyName("computerid")]
        public string ComputerId { get; set; } = Environment.MachineName;

        /// <summary>
        /// 机台编码
        /// </summary>
        [JsonPropertyName("fixtureid")]
        public string FixtureId { get; set; } = string.Empty;

        /// <summary>
        /// 用户名，可为空
        /// </summary>
        [JsonPropertyName("username")]
        public string UserName { get; set; } = string.Empty;

        /// <summary>
        /// 密码，可为空
        /// </summary>
        [JsonPropertyName("password")]
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// 工站，可为空
        /// </summary>
        [JsonPropertyName("station")]
        public string Station { get; set; } = string.Empty;

        /// <summary>
        /// 工单号，可为空
        /// </summary>
        [JsonPropertyName("manufacturingorder")]
        public string ManufacturingOrder { get; set; } = string.Empty;
    }
}
