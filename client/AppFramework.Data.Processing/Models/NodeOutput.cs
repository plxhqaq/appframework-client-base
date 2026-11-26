namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 节点输出（强类型载荷）。
    /// 数值类工具输出 <see cref="Value"/>；滤波/适配类工具输出 <see cref="Curve"/>；
    /// 找点类算法工具输出 <see cref="Points"/>（对标老程序 PointModel）；
    /// 文本类工具输出 <see cref="StringValue"/>。
    /// 由图引擎从 <see cref="ToolResult"/> 装配，经 <see cref="ToolExecutionContext.Inputs"/>
    /// 传递给下游节点；输出节点据此做 X/Y 轴筛选判定与曲线标注。
    /// </summary>
    public sealed class NodeOutput
    {
        /// <summary>
        /// 主输出值（统计量、阈值、表达式计算值等；滤波/找点类节点为 null）
        /// </summary>
        public double? Value { get; init; }

        /// <summary>
        /// 输出曲线（滤波类节点；数据源节点亦产出曲线型输出）
        /// </summary>
        public CurveData? Curve { get; init; }

        /// <summary>
        /// 输出点集（拐点、峰谷点、指定点等；单点或多个点）
        /// </summary>
        public IReadOnlyList<CurvePoint>? Points { get; init; }

        /// <summary>
        /// 输出字符串（文本类工具输出；如数学表达式 tostring/字符串处理结果）
        /// </summary>
        public string? StringValue { get; init; }

        /// <summary>
        /// 测试项结果载荷（输出节点输出；携带名称/判定值/等级等完整信息，
        /// 供数据持久化节点收集保存）
        /// </summary>
        public TestItemResult? TestItem { get; init; }

        /// <summary>
        /// 持久化请求（数据持久化工具输出；由引擎汇总到图执行结果）
        /// </summary>
        public PersistenceRequest? Persistence { get; init; }

        /// <summary>
        /// 曲线显示请求（曲线输出工具输出；由引擎汇总到图执行结果供界面图表消费）
        /// </summary>
        public CurveDisplayRequest? CurveDisplay { get; init; }

        /// <summary>
        /// 无任何输出的空实例（上游失败节点的占位输出）
        /// </summary>
        public static NodeOutput Empty { get; } = new();
    }
}
