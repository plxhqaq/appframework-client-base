using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Mes.Models
{
    /// <summary>
    /// MES 装备测试结果上传请求。
    /// 字段名与 TestPermit 请求保持一致（全小写），与装备接口协议对齐。
    /// </summary>
    public sealed class MesTestUploadRequest
    {
        /// <summary>
        /// 产品编号（SN）
        /// </summary>
        [JsonPropertyName("productid")]
        public string ProductId { get; set; } = string.Empty;

        /// <summary>
        /// 机器编号（电脑名称）
        /// </summary>
        [JsonPropertyName("computerid")]
        public string ComputerId { get; set; } = Environment.MachineName;

        /// <summary>
        /// 机台编码
        /// </summary>
        [JsonPropertyName("fixtureid")]
        public string FixtureId { get; set; } = string.Empty;

        /// <summary>
        /// 用户名，可为空
        /// </summary>
        [JsonPropertyName("username")]
        public string UserName { get; set; } = string.Empty;

        /// <summary>
        /// 密码，可为空
        /// </summary>
        [JsonPropertyName("password")]
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// 工站，可为空
        /// </summary>
        [JsonPropertyName("station")]
        public string Station { get; set; } = string.Empty;

        /// <summary>
        /// 工单号，可为空
        /// </summary>
        [JsonPropertyName("manufacturingorder")]
        public string ManufacturingOrder { get; set; } = string.Empty;

        /// <summary>
        /// 测试结果（Pass / Fail）
        /// </summary>
        [JsonPropertyName("TestResult")]
        public string TestResult { get; set; } = string.Empty;

        /// <summary>
        /// 绑定选项，不必填
        /// </summary>
        [JsonPropertyName("BindOption")]
        public string? BindOption { get; set; }

        /// <summary>
        /// 绑定项列表，不必填
        /// </summary>
        [JsonPropertyName("BindItems")]
        public List<MesTestUploadItem>? BindItems { get; set; }

        /// <summary>
        /// 配件类型，不必填
        /// </summary>
        [JsonPropertyName("AccessoriesType")]
        public string? AccessoriesType { get; set; }

        /// <summary>
        /// 测试不良项目列表
        /// </summary>
        [JsonPropertyName("FailedItems")]
        public List<MesTestUploadItem> FailedItems { get; set; } = [];

        /// <summary>
        /// 测试通过项目列表
        /// </summary>
        [JsonPropertyName("PassedItems")]
        public List<MesTestUploadItem> PassedItems { get; set; } = [];
    }

    /// <summary>
    /// MES 装备测试结果上传项目（通过 / 不良项）
    /// </summary>
    public sealed class MesTestUploadItem
    {
        /// <summary>
        /// 测试项目名称
        /// </summary>
        [JsonPropertyName("ParamName")]
        public string ParamName { get; set; } = string.Empty;

        /// <summary>
        /// 测试值
        /// </summary>
        [JsonPropertyName("ParamValue")]
        public string ParamValue { get; set; } = string.Empty;
    }
}
