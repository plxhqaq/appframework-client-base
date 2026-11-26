using System.Text.Json.Serialization;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Service.Profile.Models
{
    /// <summary>
    /// 测试档案主模型（System.Text.Json 可序列化，字段默认值与旧档案语义一致）。
    /// 每档案一个 JSON 文件，由 <see cref="Manager.ProfileManager"/> 经 <see cref="Serialization.ProfileJson"/> 持久化。
    /// </summary>
    public sealed class TestProfile
    {
        /// <summary>
        /// 档案名称（唯一键，同时作为文件名）
        /// </summary>
        public string ProfileName { get; set; } = string.Empty;

        /// <summary>
        /// 归属测试模块 ID（空 = 遗留/未分类）。决定档案落盘子目录 <c>Profiles/{ModuleId}/</c>，
        /// 并作为 <see cref="ModuleSection"/> 多态序列化的判别器。
        /// </summary>
        public string ModuleId { get; set; } = string.Empty;

        /// <summary>
        /// 模块私有档案段（多态，按 <see cref="ModuleId"/> 判别具体类型；空 = 无）。
        /// 由 <see cref="Serialization.ModuleProfileSectionConverter"/>（经 <see cref="Serialization.ProfileJson"/> 注册）读写，
        /// 未注册模块的段降级为 null。
        /// </summary>
        public IModuleProfileSection? ModuleSection { get; set; }

        /// <summary>
        /// 档案描述
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// 创建时间
        /// </summary>
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>
        /// 最后修改时间
        /// </summary>
        public DateTime ModifiedAt { get; set; } = DateTime.Now;

        /// <summary>
        /// 档案版本号（每次保存自增）
        /// </summary>
        public int Version { get; set; } = 1;

        /// <summary>
        /// 序列号校验规则（空 = 不校验；模式由 CodeRuleRegularExpressionEnable 决定，
        /// 对应旧档案 ArchiveModel.CodeRule）
        /// </summary>
        public string CodeRule { get; set; } = string.Empty;

        /// <summary>
        /// true = 正则模式；false = 通配符模式（等长匹配，* 为任意字符，旧程序语义）
        /// </summary>
        public bool CodeRuleRegularExpressionEnable { get; set; } = false;

        /// <summary>
        /// 浮点数精度开关（默认开启）：true = 落库/落盘/上传时把浮点值按 <see cref="SavedValueDecimalPlaces"/>
        /// 做 Math.Round 后再输出（避免 IEEE754 尾差与超出物理测量极限的无意义位）；
        /// false = 输出原始 double。旧档案缺该字段时同样按开启处理（与新建档案一致）。
        /// </summary>
        public bool SavedValueRoundingEnable { get; set; } = true;

        /// <summary>
        /// 保存浮点小数位数（仅 <see cref="SavedValueRoundingEnable"/> 开启时生效，默认 5 位；
        /// 实际取值在保存链路按 0..15 收敛）。
        /// </summary>
        public int SavedValueDecimalPlaces { get; set; } = 5;

        /// <summary>
        /// 生效的保存小数位数：开关关闭时为 null（保存原始精度）；
        /// 持久化链路据此决定是否对载荷做 Math.Round。不参与序列化。
        /// </summary>
        [JsonIgnore]
        public int? EffectiveSavedValueDecimalPlaces => SavedValueRoundingEnable ? SavedValueDecimalPlaces : null;

        /// <summary>
        /// 数据链图（DAG：数据源→输入适配器→算法→输出项）；
        /// 旧档案的 "Pipeline" 节点加载时被忽略，回退默认空图（含三个 Source 节点）。
        /// STJ 对带 setter 的集合/对象属性按新实例整体赋值，默认初始化的空图会被 JSON 覆盖，
        /// 无需迁移前 Newtonsoft 的 ObjectCreationHandling.Replace。
        /// </summary>
        public ProcessingGraphDefinition DataGraph { get; set; } = ProcessingGraphDefinition.CreateDefaultGraph();
    }
}
