using System.Text.Json.Serialization;

namespace AppFramework.Hardware.DataAcquisition.Models
{
    /// <summary>
    /// 通用采集数据记录。
    /// 将采集到的强类型数据连同来源标识、时间戳和扩展属性一起包装，
    /// 作为采集器 → 适配器 → 事件总线之间传递的统一载体。
    /// </summary>
    /// <typeparam name="T">数据类型</typeparam>
    public sealed class DataCollectorRecord<T>
    {
        /// <summary>
        /// 数据来源标识（通常为采集器名称）
        /// </summary>
        [JsonPropertyName("source")]
        public string Source { get; init; } = string.Empty;

        /// <summary>
        /// 采集时间戳（毫秒级 Unix 时间戳）
        /// </summary>
        [JsonPropertyName("timestamp")]
        public long Timestamp { get; init; }

        /// <summary>
        /// 强类型采集数据
        /// </summary>
        [JsonPropertyName("data")]
        public T Data { get; init; } = default!;

        /// <summary>
        /// 扩展属性，用于传递采集器自定义的附加信息
        /// </summary>
        [JsonPropertyName("properties")]
        public Dictionary<string, object> Properties { get; init; } = [];
    }
}
