namespace AppFramework.Data.Processing.Abstractions
{
    /// <summary>
    /// 工具参数编辑控件类型（数据链编辑器据此选择参数编辑模板）。
    /// 描述符随工具所在程序集分发（<see cref="IDataProcessingTool.GetParameterDescriptors"/>），
    /// 主程序亦保留静态参数目录（ToolParameterCatalog）供内置工具登记。
    /// </summary>
    public enum ToolParameterKind
    {
        /// <summary>整数（NumericUpDown）</summary>
        Integer,

        /// <summary>浮点数（NumericUpDown）</summary>
        Double,

        /// <summary>布尔（CheckBox）</summary>
        Boolean,

        /// <summary>枚举选项（ComboBox，候选见 <see cref="ToolParameterDescriptor.Options"/>）</summary>
        Enum,

        /// <summary>区间范围字符串（TextBox，格式 "[低,高];[低2,高2]"）</summary>
        Range,

        /// <summary>普通字符串（TextBox）</summary>
        String,

        /// <summary>颜色字符串（预览色块 + 色板下拉，值形如 #RRGGBB）</summary>
        Color,

        /// <summary>表达式字符串（TextBox，Flee 语法）</summary>
        Expression,

        /// <summary>上游节点引用（ComboBox，候选为本节点的直接上游节点名）</summary>
        StepReference,

        /// <summary>变量映射字典（键值对行编辑：表达式变量名 → 上游节点名）</summary>
        VariableMap,

        /// <summary>文件路径（TextBox + 浏览按钮）</summary>
        File,

        /// <summary>数值列表（条目化输入，逐条添加测量值；存储为逗号分隔序列）</summary>
        DoubleList,

        /// <summary>点列表（条目化输入，每行 x,y；存储为分号连接 "x1,y1;x2,y2"）</summary>
        PointList,

        /// <summary>文件路径列表（条目化输入，逐条添加文件；存储为分号分隔路径）</summary>
        FileList
    }

    /// <summary>
    /// 工具参数描述符（插件工具经 <see cref="IDataProcessingTool.GetParameterDescriptors"/> 自带；
    /// 未提供描述符的工具在编辑器中回退为通用键值对编辑）。
    /// </summary>
    public sealed class ToolParameterDescriptor
    {
        /// <summary>参数键（写入 GraphNode.Parameters 的键名）</summary>
        public string Key { get; init; } = string.Empty;

        /// <summary>显示名资源 Key（ARC_Param_*）</summary>
        public string DisplayNameKey { get; init; } = string.Empty;

        /// <summary>编辑控件类型</summary>
        public ToolParameterKind Kind { get; init; }

        /// <summary>默认值（新建节点时初始化 Parameters；null 表示不写入）</summary>
        public object? DefaultValue { get; init; }

        /// <summary>枚举候选值（Kind=Enum 时有效）</summary>
        public IReadOnlyList<string> Options { get; init; } = [];

        /// <summary>文件选择过滤器（Kind=File 时有效，如 "曲线文件 (*.csv)|*.csv|所有文件 (*.*)|*.*"；空=所有文件）</summary>
        public string FileFilter { get; init; } = string.Empty;

        /// <summary>输入提示文案（直接显示，多为参数格式说明）</summary>
        public string Hint { get; init; } = string.Empty;

        /// <summary>是否可选参数（可选且未填写时不写入 Parameters）</summary>
        public bool IsOptional { get; init; }

        /// <summary>
        /// 显隐联动条件键（逗号分隔多个参数键，如 "mode" 或 "xMode,yMode"；空=始终显示）。
        /// 当任一被引用参数的当前值命中 <see cref="VisibleWhenValues"/> 时该参数可见。
        /// </summary>
        public string VisibleWhenKey { get; init; } = string.Empty;

        /// <summary>显隐联动命中值（逗号分隔，如 "Scale,Linear"；<see cref="VisibleWhenKey"/> 非空时有效）</summary>
        public string VisibleWhenValues { get; init; } = string.Empty;
    }
}
