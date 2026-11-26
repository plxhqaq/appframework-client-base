using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.IoT.Models
{
    /// <summary>
    /// IoT 设备监控数据上报请求。字段名为接口要求的驼峰形式。
    /// </summary>
    public sealed class IoTMonitorRequest
    {
        /// <summary>
        /// 设备编码
        /// </summary>
        [JsonPropertyName("deviceEnCode")]
        public string DeviceEnCode { get; set; } = string.Empty;

        /// <summary>
        /// 发送时间
        /// </summary>
        [JsonPropertyName("sendTime")]
        public DateTimeOffset SendTime { get; set; } = DateTimeOffset.Now;

        /// <summary>
        /// 报警信息
        /// </summary>
        [JsonPropertyName("alarmMessages")]
        public string AlarmMessages { get; set; } = string.Empty;

        /// <summary>
        /// 监控参数列表
        /// </summary>
        [JsonPropertyName("updateParams")]
        public List<IoTParameter> UpdateParams { get; set; } = [];
    }
}
