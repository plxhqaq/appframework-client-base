
using AppFramework.Core.Internationalization;

namespace AppFramework.Hardware.Abstractions
{
    /// <summary>连接参数编辑器类型（供设置页动态表单渲染与保存校验）</summary>
    public enum PropertyEditorKind
    {
        /// <summary>文本编辑器</summary>
        Text,

        /// <summary>整数编辑器（保存时按 Min/Max 校验）</summary>
        Integer,

        /// <summary>下拉选择编辑器（选项由 ChoicesProvider 惰性提供，落库写选中项 Value）</summary>
        Choice
    }

    /// <summary>
    /// Choice 编辑器的一个候选项。
    /// </summary>
    /// <param name="Value">落库值（写入 Settings 字符串字典的持久化值）</param>
    /// <param name="Display">组合显示名（供下拉展示，自由格式；资源缺键时的兜底文本）</param>
    public sealed record ChoiceOption(string Value, string Display)
    {
        /// <summary>
        /// 本地化显示名资源键（可选；约定同 ARC_Option_*：缺键即回退 <see cref="Display"/>，
        /// 不触发索引器的漏配防呆）。声明方只写键名，取词发生在展示层
        /// <see cref="LocalizedDisplay"/>。
        /// </summary>
        public string? DisplayKey { get; init; }

        /// <summary>当前语言下的展示名（下拉 DisplayMemberPath 绑定项）：经资源键取词，缺键回退裸 Display；落库仍写 Value，不受翻译影响</summary>
        public string LocalizedDisplay => DisplayKey is null
            ? Display
            : LanguageManager.Instance.TryGet(DisplayKey) ?? Display;
    }

    /// <summary>
    /// 插件声明的一条连接参数元数据（键/本地化标签/编辑器类型/默认值/取值范围）。
    /// 采集器/PLC 实例的连接参数以字符串字典持久化，键由此描述符声明。
    /// </summary>
    public sealed class ConnectionPropertyDescriptor
    {
        /// <summary>参数键（Settings 字典的键，须在插件内唯一）</summary>
        public required string Key { get; init; }

        /// <summary>本地化显示名资源键（如 HSW_LocalIp）</summary>
        public required string DisplayNameKey { get; init; }

        /// <summary>本地化悬浮提示资源键（可选，null 时不显示提示）</summary>
        public string? TooltipKey { get; init; }

        /// <summary>编辑器类型（缺省 Text）</summary>
        public PropertyEditorKind Kind { get; init; } = PropertyEditorKind.Text;

        /// <summary>默认值文本（运行时解析缺失键回退该值）</summary>
        public string DefaultValue { get; init; } = string.Empty;

        /// <summary>数值下限（Kind=Integer 时有效，缺省无限制）</summary>
        public double? Min { get; init; }

        /// <summary>数值上限（Kind=Integer 时有效，缺省无限制）</summary>
        public double? Max { get; init; }

        /// <summary>
        /// Choice 选项惰性提供者（Kind=Choice 时有效）：每次下拉展开时求值，
        /// 便于反映运行时网卡等有状态枚举源；无 WPF 依赖，由插件用纯 BCL 实现。
        /// </summary>
        public Func<IReadOnlyList<ChoiceOption>>? ChoicesProvider { get; init; }

        /// <summary>
        /// 条件可见性：依赖的参数键（null = 始终可见）。
        /// 设置页监听该键当前值，仅当值命中 <see cref="VisibleWhenValues"/> 时显示本参数编辑器
        /// （典型用法：串口/网口参数组按「传输模式」当前值切换显隐）。
        /// </summary>
        public string? VisibleWhenKey { get; init; }

        /// <summary>
        /// 条件可见性：命中集合（VisibleWhenKey 非空时必填，OrdinalIgnoreCase 比较）。
        /// </summary>
        public IReadOnlySet<string>? VisibleWhenValues { get; init; }

        /// <summary>
        /// 是否归入「自动扫码」设置块（true 时设置页渲染在自动扫码分组内，随 AutoScan 开关显隐；
        /// 典型用法：独立触发通道的连接参数，仅在开启自动扫码时才有配置意义）。
        /// </summary>
        public bool AutoScanSection { get; init; }
    }
}
