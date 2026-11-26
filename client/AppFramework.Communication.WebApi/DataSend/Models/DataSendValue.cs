using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.DataSend.Models
{
    /// <summary>
    /// 数采数据上报请求（单条）。字段名为接口要求的全大写形式。
    /// </summary>
    public sealed class DataSendValue
    {
        /// <summary>
        /// 设备名称
        /// </summary>
        [JsonPropertyName("DEVICENAME")]
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>
        /// 产品序列号
        /// </summary>
        [JsonPropertyName("SNCODE")]
        public string SnCode { get; set; } = string.Empty;

        /// <summary>
        /// 测试结果
        /// </summary>
        [JsonPropertyName("OUTCOME")]
        public string Outcome { get; set; } = string.Empty;

        /// <summary>
        /// 发送时间
        /// </summary>
        [JsonPropertyName("SENDTIME")]
        public string SendTime { get; set; } = string.Empty;

        /// <summary>
        /// 关联文件名
        /// </summary>
        [JsonPropertyName("FILENAME")]
        public string FileName { get; set; } = string.Empty;

        /// <summary>
        /// 测试项数据：项名 -> 值
        /// </summary>
        [JsonPropertyName("DATA")]
        public Dictionary<string, string> Data { get; set; } = [];
    }
}
