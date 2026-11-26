using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.IoT.Models
{
    /// <summary>
    /// IoT 数据采集（按 SFC）上报请求。字段名为接口要求的驼峰形式。
    /// </summary>
    public sealed class IoTDataCollectRequest
    {
        /// <summary>
        /// 站点，工厂或生产站点的标识
        /// </summary>
        [JsonPropertyName("site")]
        public string Site { get; set; } = string.Empty;

        /// <summary>
        /// 活动 ID，唯一标识一个具体的生产活动、工单或任务步骤
        /// </summary>
        [JsonPropertyName("activityId")]
        public string ActivityId { get; set; } = string.Empty;

        /// <summary>
        /// 资源，执行操作所涉及的具体资源，如设备编号、产线编号、工位编号
        /// </summary>
        [JsonPropertyName("resource")]
        public string Resource { get; set; } = string.Empty;

        /// <summary>
        /// 数据收集组版本号
        /// </summary>
        [JsonPropertyName("dcGroupRevision")]
        public string DcGroupRevision { get; set; } = string.Empty;

        /// <summary>
        /// 发送时间
        /// </summary>
        [JsonPropertyName("sendTime")]
        public DateTimeOffset SendTime { get; set; } = DateTimeOffset.Now;

        /// <summary>
        /// 产品编码
        /// </summary>
        [JsonPropertyName("sfc")]
        public string Sfc { get; set; } = string.Empty;

        /// <summary>
        /// 测试结果是否 OK
        /// </summary>
        [JsonPropertyName("isOK")]
        public bool IsOk { get; set; }

        /// <summary>
        /// 采集参数列表
        /// </summary>
        [JsonPropertyName("parametricDataArray")]
        public List<IoTParameter> ParametricDataArray { get; set; } = [];
    }
}
