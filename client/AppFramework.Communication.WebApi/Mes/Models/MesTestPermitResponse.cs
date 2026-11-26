using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Mes.Models
{
    /// <summary>
    /// MES 过漏站校验响应
    /// </summary>
    public sealed class MesTestPermitResponse
    {
        /// <summary>
        /// 测试许可，MES 以字符串形式返回布尔值
        /// </summary>
        [JsonPropertyName("TestPermit")]
        public string TestPermit { get; set; } = string.Empty;

        /// <summary>
        /// 错误码
        /// </summary>
        [JsonPropertyName("ErrorCode")]
        public string ErrorCode { get; set; } = string.Empty;

        /// <summary>
        /// 错误信息
        /// </summary>
        [JsonPropertyName("ErrorInfo")]
        public string ErrorInfo { get; set; } = string.Empty;

        /// <summary>
        /// 服务端时间
        /// </summary>
        [JsonPropertyName("DateTime")]
        public string RecordTime { get; set; } = string.Empty;

        /// <summary>
        /// 工单信息
        /// </summary>
        [JsonPropertyName("OrderInfo")]
        public MesOrderInfo OrderInfo { get; set; } = new();

        /// <summary>
        /// 测试许可的布尔形式。<see cref="TestPermit"/> 无法解析为布尔时视为不允许。
        /// </summary>
        [JsonIgnore]
        public bool IsPermitted => bool.TryParse(TestPermit, out bool value) && value;
    }

    /// <summary>
    /// MES 工单信息
    /// </summary>
    public sealed class MesOrderInfo
    {
        /// <summary>
        /// 语言
        /// </summary>
        [JsonPropertyName("Language")]
        public string Language { get; set; } = string.Empty;

        /// <summary>
        /// 存放位置
        /// </summary>
        [JsonPropertyName("Location")]
        public string Location { get; set; } = string.Empty;

        /// <summary>
        /// 文件名
        /// </summary>
        [JsonPropertyName("FileName")]
        public string FileName { get; set; } = string.Empty;

        /// <summary>
        /// 项目名称
        /// </summary>
        [JsonPropertyName("ProjectName")]
        public string ProjectName { get; set; } = string.Empty;

        /// <summary>
        /// 机种
        /// </summary>
        [JsonPropertyName("Model")]
        public string Model { get; set; } = string.Empty;

        /// <summary>
        /// BOM 版本
        /// </summary>
        [JsonPropertyName("BOM")]
        public string Bom { get; set; } = string.Empty;
    }
}
