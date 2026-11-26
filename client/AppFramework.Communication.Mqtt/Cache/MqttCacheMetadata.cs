using System.Text.Json.Serialization;

namespace AppFramework.Communication.Mqtt.Cache
{
    /// <summary>
    /// MQTT 缓存元数据。缓存到磁盘时，将 MQTT 特有的发布参数（主题、QoS、保留标志）
    /// 与实际报文一起序列化，以便刷新缓存时还原完整的发布上下文。
    /// </summary>
    internal sealed class MqttCacheMetadata
    {
        [JsonPropertyName("topic")]
        public string Topic { get; set; } = string.Empty;

        [JsonPropertyName("qos_level")]
        public int QosLevel { get; set; } = 1;

        [JsonPropertyName("retained")]
        public bool Retained { get; set; }

        [JsonPropertyName("payload_json")]
        public string PayloadJson { get; set; } = string.Empty;
    }
}
