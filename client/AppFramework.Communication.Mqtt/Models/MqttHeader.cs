using System.Text.Json.Serialization;

namespace AppFramework.Communication.Mqtt.Models
{
    /// <summary>
    /// MQTT 报文头部模型（所有字段必填，不可缺失、为空）。
    /// 存储报文基础标识、版本、时间、校验信息。
    /// </summary>
    public sealed class MqttHeader
    {
        /// <summary>
        /// 报文协议版本号，固定为 "1.0"，用于服务端解析兼容
        /// </summary>
        [JsonPropertyName("version")]
        public string Version { get; set; } = "1.0";

        /// <summary>
        /// 报文类型，固定为 "telemetry"，代表设备数据上报
        /// </summary>
        [JsonPropertyName("message_type")]
        public string MessageType { get; set; } = "telemetry";

        /// <summary>
        /// SN 唯一序列号，全局唯一，不可重复
        /// </summary>
        [JsonPropertyName("sn")]
        public string Sn { get; set; } = string.Empty;

        /// <summary>
        /// SN 检测结果：PASS（正常）、FAIL（异常）
        /// </summary>
        [JsonPropertyName("testresults")]
        public string TestResults { get; set; } = "PASS";

        /// <summary>
        /// 设备所属工位 / 产线编码，用于点位区分
        /// </summary>
        [JsonPropertyName("stationcode")]
        public string StationCode { get; set; } = string.Empty;

        /// <summary>
        /// 数据采集时间戳，毫秒级 Unix 时间戳，必须为数字类型
        /// </summary>
        [JsonPropertyName("timestamp")]
        public long Timestamp { get; set; }
    }
}
