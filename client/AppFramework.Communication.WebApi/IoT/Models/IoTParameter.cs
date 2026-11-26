using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.IoT.Models
{
    /// <summary>
    /// IoT 采集参数项
    /// </summary>
    public sealed class IoTParameter
    {
        /// <summary>
        /// 参数名称，例如 Temperature、Humidity
        /// </summary>
        [JsonPropertyName("Name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// 参数类型
        /// </summary>
        [JsonPropertyName("Type")]
        public ParameterDataType Type { get; set; }

        /// <summary>
        /// 参数值，统一用字符串表示，由服务端解析
        /// </summary>
        [JsonPropertyName("Value")]
        public string Value { get; set; } = string.Empty;

        /// <summary>
        /// 单位，可为空
        /// </summary>
        [JsonPropertyName("Unit")]
        public string Unit { get; set; } = string.Empty;

        public IoTParameter()
        {
        }

        public IoTParameter(string name, string value, ParameterDataType type = ParameterDataType.Text, string unit = "")
        {
            Name = name;
            Value = value;
            Type = type;
            Unit = unit;
        }
    }
}
