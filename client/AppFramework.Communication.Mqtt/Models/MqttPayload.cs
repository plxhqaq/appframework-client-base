using System.Text.Json.Serialization;

namespace AppFramework.Communication.Mqtt.Models
{
    /// <summary>
    /// MQTT 完整上报报文模型。
    /// 由 header 报文头部和 body 设备业务主体两部分组成，结构固定。
    /// </summary>
    public sealed class MqttPayload
    {
        /// <summary>
        /// 报文头部：存储报文基础标识、版本、时间、校验信息，所有字段必填
        /// </summary>
        [JsonPropertyName("header")]
        public MqttHeader Header { get; set; } = new();

        /// <summary>
        /// 报文主体：存储设备信息、监测参数、自定义扩展数据
        /// </summary>
        [JsonPropertyName("body")]
        public MqttBody Body { get; set; } = new();
    }
}
