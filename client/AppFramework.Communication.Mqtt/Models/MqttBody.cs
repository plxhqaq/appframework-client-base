using System.Text.Json.Serialization;

namespace AppFramework.Communication.Mqtt.Models
{
    /// <summary>
    /// MQTT 报文主体模型。
    /// 存储设备信息、监测参数、自定义扩展数据。
    /// </summary>
    public sealed class MqttBody
    {
        /// <summary>
        /// 设备业务唯一编号
        /// </summary>
        [JsonPropertyName("device_id")]
        public string DeviceId { get; set; } = string.Empty;

        /// <summary>
        /// 设备类型名称，自定义标识设备品类
        /// </summary>
        [JsonPropertyName("device_type")]
        public string DeviceType { get; set; } = string.Empty;

        /// <summary>
        /// 设备当前内网 IP 地址
        /// </summary>
        [JsonPropertyName("ip_address")]
        public string IpAddress { get; set; } = string.Empty;

        /// <summary>
        /// 设备标准监测参数数组，支持多参数配置，至少包含 1 组参数
        /// </summary>
        [JsonPropertyName("parameters")]
        public List<MqttParameter> Parameters { get; set; } = [];

        /// <summary>
        /// 自定义设备数据字段，JSON 对象格式，无字段数量、类型限制。
        /// 可自由扩展设备运行数据、故障信息、工况参数、日志等自定义业务数据。
        /// 无自定义数据时，保留空对象，禁止删除该字段。
        /// </summary>
        [JsonPropertyName("machindata")]
        public Dictionary<string, object> Machindata { get; set; } = [];
    }
}
