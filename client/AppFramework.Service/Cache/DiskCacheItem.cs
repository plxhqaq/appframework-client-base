using System.Text.Json.Serialization;

namespace AppFramework.Service.Cache
{
    /// <summary>
    /// 通用磁盘缓存项模型。
    /// 将待发送数据连同元信息一起缓存到磁盘，以便后续按时间戳顺序重发。
    /// </summary>
    public sealed class DiskCacheItem
    {
        /// <summary>
        /// 缓存分类（如 "MqttUpload"、"MesSendValue"），用于隔离不同业务的缓存数据
        /// </summary>
        [JsonPropertyName("category")]
        public string Category { get; set; } = string.Empty;

        /// <summary>
        /// 缓存时间戳（毫秒级 Unix 时间戳，用于排序）
        /// </summary>
        [JsonPropertyName("timestamp")]
        public long Timestamp { get; set; }

        /// <summary>
        /// 序列化后的数据内容（由调用方决定格式与含义）
        /// </summary>
        [JsonPropertyName("payload_json")]
        public string PayloadJson { get; set; } = string.Empty;

        /// <summary>
        /// 缓存文件名（运行时赋值，不序列化）
        /// </summary>
        [JsonIgnore]
        public string FileName { get; set; } = string.Empty;
    }
}
