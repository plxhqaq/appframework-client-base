using System.Text.Json.Serialization;
using AppFramework.Entity.History;

namespace AppFramework.Service.Persistence.Spool
{
    /// <summary>
    /// 单条 Spool 记录：包含入库失败时丢失的完整数据（HistoryRecord + HistoryRecordData）。
    /// 序列化为 JSON Lines 的每行内容。
    /// </summary>
    public sealed class SpoolEntry
    {
        /// <summary>写入 spool 的时间戳（用于排序与过期判断）</summary>
        [JsonPropertyName("spooledAt")]
        public DateTime SpooledAt { get; set; } = DateTime.Now;

        /// <summary>重试失败次数（连续失败 N 次后移入 failed/ 目录）</summary>
        [JsonPropertyName("retryCount")]
        public int RetryCount { get; set; }

        [JsonPropertyName("record")]
        public HistoryRecord Record { get; set; } = null!;

        [JsonPropertyName("data")]
        public HistoryRecordData? Data { get; set; }
    }
}
