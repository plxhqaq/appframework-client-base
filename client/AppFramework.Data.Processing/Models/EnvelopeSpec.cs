namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 包络判定模式（曲线输出工具的判定开关）。
    /// </summary>
    public enum EnvelopeMode
    {
        /// <summary>不判定（旧档案默认：曲线仅显示，不参与总结果）</summary>
        Off = 0,

        /// <summary>上下限为 Flee 表达式（变量名默认 x，逐点求值）</summary>
        Equation = 1,

        /// <summary>上下限为离散点集（按 X 插值）</summary>
        Points = 2,

        /// <summary>
        /// 标样曲线输入模式：编辑期按标样 + 检测范围 + 上下限生成点集包络并存盘；
        /// 运行时语义等同 <see cref="Points"/>（仅读已存 upperPoints/lowerPoints，不再读标样文件）。
        /// </summary>
        StandardCurve = 3
    }

    /// <summary>
    /// 标样包络上下限算法（StandardCurve 模式生成上下限点集时使用）。
    /// </summary>
    public enum EnvelopeLimitMode
    {
        /// <summary>偏移量：上限=标样Y+上限值，下限=标样Y-下限值（绝对量）</summary>
        Offset = 0,

        /// <summary>百分比：上限=标样Y×(1+上限值%)，下限=标样Y×(1-下限值%)</summary>
        Percent = 1
    }

    /// <summary>
    /// 点集包络在 X 区间内的界值插值方式（区间外一律按最近端点值钳制）。
    /// </summary>
    public enum EnvelopeInterpolation
    {
        /// <summary>钳制：区间内线性插值，区间外取最近端点值</summary>
        Clamp = 0,

        /// <summary>线性插值</summary>
        Linear = 1,

        /// <summary>阶梯：取不大于 x 的最后一个点的界值</summary>
        Step = 2
    }

    /// <summary>
    /// 曲线包络判定规格（曲线输出工具参数装配产物）。定义上下限（方程或点集）、
    /// 点集插值方式与容差。判定语义：对采集曲线每个点，其 Y 须落在
    /// <c>[lower(x) - Tolerance, upper(x) + Tolerance]</c> 内，越界即 NG。
    /// </summary>
    public sealed class EnvelopeSpec
    {
        /// <summary>判定模式</summary>
        public EnvelopeMode Mode { get; init; } = EnvelopeMode.Off;

        /// <summary>上限表达式（Flee，变量名默认 x）；Equation 模式用</summary>
        public string? UpperExpression { get; init; }

        /// <summary>下限表达式（Flee，变量名默认 x）；Equation 模式用</summary>
        public string? LowerExpression { get; init; }

        /// <summary>上限点集 (X, 上限Y)；Points 模式用</summary>
        public (double X, double Y)[]? UpperPoints { get; init; }

        /// <summary>下限点集 (X, 下限Y)；Points 模式用</summary>
        public (double X, double Y)[]? LowerPoints { get; init; }

        /// <summary>点集插值方式</summary>
        public EnvelopeInterpolation Interpolation { get; init; } = EnvelopeInterpolation.Clamp;

        /// <summary>表达式自变量名（默认 "x"）</summary>
        public string VariableName { get; init; } = "x";

        /// <summary>容差：可接受带在上下限之外再放宽的量（0 = 严格按包络）</summary>
        public double Tolerance { get; init; }
    }

    /// <summary>
    /// 包络判定结果。<see cref="Error"/> 非空表示配置非法（无法判定）；否则
    /// <see cref="IsOk"/> 给出包络内/外结论，<see cref="FirstViolationIndex"/> 为首个超差点索引。
    /// </summary>
    /// <param name="IsOk">是否全部点在包络内（配置非法时为 false）</param>
    /// <param name="Error">配置/求值错误信息（成功判定时为 null）</param>
    /// <param name="FirstViolationIndex">首个超差点在采集曲线中的索引（OK 或无超差为 -1）</param>
    /// <param name="ViolationCount">超差点总数（仅严格模式统计；非严格模式首个即短路，最多为 1）</param>
    /// <param name="MaxDeviation">最大越界偏差（仅严格模式统计；否则为 0）</param>
    public readonly record struct EnvelopeResult(
        bool IsOk,
        string? Error,
        int FirstViolationIndex,
        int ViolationCount,
        double MaxDeviation);
}
