using System.Text.Json.Serialization;

namespace AppFramework.Communication.Mqtt.Models
{
    /// <summary>
    /// 设备监测参数模型（parameters 数组中的单个元素）。
    /// 所有子字段固定且必填。
    /// </summary>
    public sealed class MqttParameter
    {
        /// <summary>
        /// 参数唯一标识，小写英文命名，不可重复
        /// </summary>
        [JsonPropertyName("param_key")]
        public string ParamKey { get; set; } = string.Empty;

        /// <summary>
        /// 参数实时采集数值，纯数字类型，禁止字符串包裹。
        /// 使用 object 类型以保留原始数值类型（int / double 均可正确序列化）。
        /// </summary>
        [JsonPropertyName("param_value")]
        public object? ParamValue { get; set; }

        /// <summary>
        /// 参数运行状态文字描述
        /// </summary>
        [JsonPropertyName("param_str")]
        public string ParamStr { get; set; } = string.Empty;

        /// <summary>
        /// 参数正常运行最小值阈值，数字类型
        /// </summary>
        [JsonPropertyName("min_threshold")]
        public object? MinThreshold { get; set; }

        /// <summary>
        /// 参数正常运行最大值阈值，数字类型
        /// </summary>
        [JsonPropertyName("max_threshold")]
        public object? MaxThreshold { get; set; }

        /// <summary>
        /// 单参数检测结果，仅 PASS / FAIL
        /// </summary>
        [JsonPropertyName("testresults")]
        public string TestResults { get; set; } = "PASS";

        /// <summary>
        /// 参数物理单位，无单位则填空字符串
        /// </summary>
        [JsonPropertyName("unit")]
        public string Unit { get; set; } = string.Empty;

        /// <summary>
        /// 测试毫秒数
        /// </summary>
        [JsonPropertyName("elapsed_ms")]
        public string ElapsedMs { get; set; } = "0";

        /// <summary>
        /// 备注
        /// </summary>
        [JsonPropertyName("remark")]
        public string Remark { get; set; } = string.Empty;
    }
}
