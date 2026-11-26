namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 工具执行结果。
    /// 数值类工具输出 <see cref="Value"/>；滤波类工具输出 <see cref="OutputCurve"/>；
    /// 找点类工具输出 <see cref="Points"/>（传递给输出节点做 X/Y 轴判定与曲线标注）；
    /// 补偿（value*K+B）与范围判定由图引擎在输出节点统一应用，工具本身只产出原始结果。
    /// </summary>
    public sealed class ToolResult
    {
        /// <summary>
        /// 是否计算成功
        /// </summary>
        public bool IsSuccess { get; init; }

        /// <summary>
        /// 失败时的错误信息
        /// </summary>
        public string? Error { get; init; }

        /// <summary>
        /// 主输出值（统计量、坐标、判定值等；滤波类工具为 null）
        /// </summary>
        public double? Value { get; init; }

        /// <summary>
        /// 输出曲线（滤波类工具）；数值类工具为 null
        /// </summary>
        public CurveData? OutputCurve { get; init; }

        /// <summary>
        /// 输出曲线加入曲线集合时使用的键（默认由步骤定义的 OutputCurveKey 决定，工具可覆盖）
        /// </summary>
        public string? OutputCurveKey { get; init; }

        /// <summary>
        /// 附加输出（如拐点坐标、峰谷点等，键自定义）
        /// </summary>
        public IReadOnlyDictionary<string, object?>? Outputs { get; init; }

        /// <summary>
        /// 输出点集（拐点、峰谷点、指定点等；对标老程序 PointModel 输出通道，
        /// 供输出节点按 JudgeAxis 筛选判定并作曲线标注）
        /// </summary>
        public IReadOnlyList<CurvePoint>? Points { get; init; }

        /// <summary>
        /// 输出字符串（文本类工具输出；如数学表达式字符串结果）
        /// </summary>
        public string? StringValue { get; init; }

        /// <summary>
        /// 持久化请求（数据持久化工具输出；其余工具为 null）
        /// </summary>
        public PersistenceRequest? Persistence { get; init; }

        /// <summary>
        /// 曲线显示请求（曲线输出工具输出；其余工具为 null）
        /// </summary>
        public CurveDisplayRequest? CurveDisplay { get; init; }

        /// <summary>
        /// 创建成功结果
        /// </summary>
        public static ToolResult Success(double? value, CurveData? outputCurve = null, string? outputCurveKey = null,
            IReadOnlyDictionary<string, object?>? outputs = null,
            IReadOnlyList<CurvePoint>? points = null,
            string? stringValue = null,
            PersistenceRequest? persistence = null,
            CurveDisplayRequest? curveDisplay = null)
        {
            return new ToolResult
            {
                IsSuccess = true,
                Value = value,
                OutputCurve = outputCurve,
                OutputCurveKey = outputCurveKey,
                Outputs = outputs,
                Points = points,
                StringValue = stringValue,
                Persistence = persistence,
                CurveDisplay = curveDisplay
            };
        }

        /// <summary>
        /// 创建失败结果
        /// </summary>
        public static ToolResult Fail(string error)
        {
            return new ToolResult { IsSuccess = false, Error = error };
        }
    }
}
