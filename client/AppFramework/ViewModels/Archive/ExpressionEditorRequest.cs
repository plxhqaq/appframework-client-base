using AppFramework.Data.Processing.Models;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 表达式取值轴掩码（对齐老程序 <c>VariableAxisType</c>：None=0 / X=1 / Y=2 / XY=3）。
    /// <see cref="ExpressionEditorVariable.AllowedAxes"/> 用作「哪些单选可点」的标志位，
    /// <see cref="ExpressionEditorVariable.SelectedAxis"/> 用作已选中的单选值。
    /// </summary>
    [System.Flags]
    public enum ExpressionEditorAxis
    {
        /// <summary>无（不参与坐标取值）</summary>
        None = 0,

        /// <summary>取 X 轴</summary>
        X = 1,

        /// <summary>取 Y 轴</summary>
        Y = 2,

        /// <summary>取 XY（X|Y）</summary>
        XY = X | Y
    }

    /// <summary>
    /// 表达式编辑器可选变量：一个可插入表达式的变量项。
    /// 向导计算项宿主与数学表达式节点宿主共用同一抽象——差别只在 <see cref="Name"/> 的取值
    /// （向导用 LegacyVariableNaming 分配的 A/B…，轴记在计算项 token；节点编辑器用变量映射行的变量名本身）。
    /// </summary>
    public sealed class ExpressionEditorVariable
    {
        /// <summary>变量名（表达式文本里使用的标识符）；Custom 模式下由用户在编辑器里命名。</summary>
        public required string Name { get; init; }

        /// <summary>
        /// Custom 模式：变量绑定的原始输入 Id（节点直接上游节点名，写回变量映射的 Step）；Auto 模式为空。
        /// </summary>
        public string InputId { get; init; } = string.Empty;

        /// <summary>Custom 模式：变量对应的上游输出类型（决定轴可选性与校验类型）；Auto 模式默认 Value。</summary>
        public DataKind InputKind { get; init; } = DataKind.Value;

        /// <summary>下拉显示文本（如 “A — 去程Y最大值1 (Y)”）</summary>
        public required string DisplayName { get; init; }

        /// <summary>
        /// 允许选取的取值轴掩码：向导按被引用测试行类型预计算老程序禁选规则
        /// （AverageY 行禁 X → 只 Y；AverageX 行禁 Y → 只 X；其余全开 XY）；节点编辑器全开。
        /// </summary>
        public ExpressionEditorAxis AllowedAxes { get; init; } = ExpressionEditorAxis.XY;

        /// <summary>默认选中的取值轴（下拉初次命中本变量时勾选的单选）</summary>
        public ExpressionEditorAxis DefaultAxis { get; init; } = ExpressionEditorAxis.Y;

        /// <summary>
        /// 编辑器里最终选定的取值轴（宿主在确定后回读它重建 token 的 Axis）。
        /// 初值取 <see cref="DefaultAxis"/>，用户在轴单选里改动即刷新此字段。
        /// </summary>
        public ExpressionEditorAxis SelectedAxis { get; set; }
    }

    /// <summary>
    /// 编辑器变量命名模式：
    /// <see cref="Auto"/>——候选与名字由宿主给定（向导计算项的 A/B 自动名，轴记回 token）；
    /// <see cref="Custom"/>——候选为「原始输入」，用户在编辑器内用自定义变量名把输入命名成变量（数学表达式节点）。
    /// </summary>
    public enum ExpressionEditorNamingMode
    {
        /// <summary>宿主预分配名字，编辑器只按名插入</summary>
        Auto,

        /// <summary>编辑器内自定义命名 + 引用原始输入</summary>
        Custom
    }

    /// <summary>
    /// 可引用的「原始输入」（Custom 模式候选）：节点的一个直接上游，插入时由用户命名为一个自定义变量。
    /// 刻意区别于已有的变量映射行——编辑器面对的是未经加工的输入本身。
    /// </summary>
    public sealed class ExpressionEditorInput
    {
        /// <summary>上游节点名（写回变量映射的 Step）</summary>
        public required string Id { get; init; }

        /// <summary>下拉显示文本</summary>
        public required string DisplayName { get; init; }

        /// <summary>上游输出类型（决定校验类型）。</summary>
        public DataKind Kind { get; init; }

        /// <summary>
        /// 允许选取的取值轴掩码。默认 None（不参与坐标取值），由宿主显式设定：
        /// 节点编辑器按输出类型推（曲线/点 → XY），向导计算项按 AverageX/AverageY 单轴禁选规则覆盖。
        /// </summary>
        public ExpressionEditorAxis AllowedAxes { get; init; } = ExpressionEditorAxis.None;

        /// <summary>下拉初次命中本输入时勾选的取值轴（默认 Y；AllowedAxes 为 None 时由 VM 回退 None）。</summary>
        public ExpressionEditorAxis DefaultAxis { get; init; } = ExpressionEditorAxis.Y;
    }

    /// <summary>
    /// 表达式编辑器开窗请求（初始文本 + 可插入变量集合 + 轴选择开关）。
    /// </summary>
    public sealed class ExpressionEditorRequest
    {
        /// <summary>初始表达式文本（编辑器文本框回填此值；可为空）</summary>
        public string CurrentText { get; init; } = string.Empty;

        /// <summary>可插入的变量列表（Auto 模式：向导传全部候选测试行变量）</summary>
        public IReadOnlyList<ExpressionEditorVariable> AvailableVariables { get; init; } = [];

        /// <summary>变量命名模式（默认 Auto：宿主预分配名字；Custom：编辑器内自定义名把原始输入命名成变量）。</summary>
        public ExpressionEditorNamingMode NamingMode { get; init; } = ExpressionEditorNamingMode.Auto;

        /// <summary>Custom 模式可引用的「原始输入」候选（数学表达式节点传其全部直接上游）。</summary>
        public IReadOnlyList<ExpressionEditorInput> AvailableInputs { get; init; } = [];

        /// <summary>Custom 模式打开时已存在的变量（来自变量映射行），编辑器在其基础上新增；确定后经 ResultVariables 回写。</summary>
        public IReadOnlyList<ExpressionEditorVariable> ExistingVariables { get; init; } = [];

        /// <summary>
        /// 是否显示取值轴单选（向导与节点编辑器均为 true；Auto 模式轴记回宿主变量 token，
        /// Custom 模式轴随自定义变量一同写回变量映射行）。
        /// </summary>
        public bool EnableAxisSelection { get; init; } = true;

        /// <summary>
        /// Auto 模式：是否显示 XY 单选。XY 语义为「点类型」，不作为用户可选项——
        /// 自定义公式行只用 X/Y，区间/查找行由宿主强制 XY 并隐藏轴区，故默认 false。
        /// </summary>
        public bool AllowXyAxisSelection { get; init; }
    }

    /// <summary>
    /// 编辑器确定后的完整结果（Custom 模式宿主需同时取变量集合写回）：文本 + 已定义变量集合。
    /// </summary>
    public sealed record ExpressionEditorResult(
        string Text,
        IReadOnlyList<ExpressionEditorVariable> Variables);
}
