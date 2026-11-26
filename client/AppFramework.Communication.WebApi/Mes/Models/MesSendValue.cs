using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Mes.Models
{
    /// <summary>
    /// MES 过站数据上报请求（单条）。字段名为 MES 接口要求的全大写形式。
    /// </summary>
    public sealed class MesSendValue
    {
        /// <summary>
        /// 设备编号
        /// </summary>
        [JsonPropertyName("DEVICENO")]
        public string DeviceNo { get; set; } = string.Empty;

        /// <summary>
        /// 产品序列号
        /// </summary>
        [JsonPropertyName("SNNO")]
        public string SnNo { get; set; } = string.Empty;

        /// <summary>
        /// 测试结果
        /// </summary>
        [JsonPropertyName("CHECKRESULT")]
        public string CheckResult { get; set; } = string.Empty;

        /// <summary>
        /// 测试工站
        /// </summary>
        [JsonPropertyName("CHECKSTATION")]
        public string CheckStation { get; set; } = string.Empty;

        /// <summary>
        /// 测试时间，格式由 MES 侧约定
        /// </summary>
        [JsonPropertyName("CREATETIME")]
        public string CreateTime { get; set; } = string.Empty;
    }
}
