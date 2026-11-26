using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Data.Processing.Tools.Statistics
{
    /// <summary>
    /// 区间统计增强工具（算法处理分区）。
    /// 输入约束：1 点（参考点，通常来自拐点/局部极值/坐标取值类工具）+ 1 曲线；
    /// 以参考点为首点参考原点做查找参数偏移（对齐旧程序 GetOffsetRangeString/AddOffset 语义）：
    /// axis=Y（在 X 区间统计 Y）时 X 范围整体偏移 point.X；
    /// axis=X（在 Y 区间统计 X）时 Y 范围整体偏移 point.Y。
    /// 参数：axis("Y"/"X")、statistic(统计项)、
    /// range(相对参考点的统计区间，如 [-10,10] 表示参考点±10，可多段)。
    /// 统计项：Max/Min/MaxAbs/First/Last 输出定位点 Points（供输出节点 X/Y 轴判定与曲线标注）；
    /// Average/Median/PeakToPeak/StdDev/RMS/AbsAverage/CV/Integral/Slope/Count 输出值类型；
    /// 输出均为原始曲线坐标（不做反变换）。
    /// </summary>
    public sealed class SectionStatisticsEnhancedTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.SectionStatisticsEnhanced";

        /// <inheritdoc />
        public string DisplayName => "区间统计增强";

        /// <inheritdoc />
        public string Description => "以参考点(点类型上游首点)为原点偏移统计区间。参数：axis=Y(在X区间统计Y)或X(在Y区间统计X)、statistic=统计项、range=相对参考点的统计区间(如\"[-10,10]\"表示参考点±10,可多段)。statistic=Max/Min/MaxAbs/First/Last输出定位点Points(供输出节点选X/Y轴)；Average/Median/PeakToPeak/StdDev/RMS/AbsAverage/CV/Integral/Slope/Count输出值。需连接1个点+1条曲线";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Algorithm;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Points;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Combination(DataKind.Points, DataKind.Curve);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public DataKind ResolveOutputKind(IReadOnlyDictionary<string, object?> parameters)
        {
            object? raw = parameters.TryGetValue("statistic", out object? value) ? value : null;
            string statistic = raw?.ToString() ?? "Max";
            return SectionStatisticMath.IsLocatedStatistic(statistic) ? DataKind.Points : DataKind.Value;
        }

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            if (!MovingAverageFilterTool.TryGetCurve(context, out CurveData? curve, out ToolResult? fail))
            {
                return fail!;
            }

            if (!TryGetReferencePoint(context, out double refX, out double refY))
            {
                return ToolResult.Fail("缺少点类型上游输入（需连接找点类算法）");
            }

            string axis = MovingAverageFilterTool.GetString(context, "axis", "Y");
            string statistic = MovingAverageFilterTool.GetString(context, "statistic", "Max");
            string rangeStr = MovingAverageFilterTool.GetString(context, "range", string.Empty);

            RangeCollection range = RangeCollection.Parse(rangeStr);
            if (range.IsEmpty)
            {
                return ToolResult.Fail("range 参数缺失或格式不正确（如 \"[-10,10]\"）");
            }

            if (!SectionStatisticMath.TryResolveAxis(axis, out bool isXAxis, out string? axisError))
            {
                return ToolResult.Fail(axisError!);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 参考点作偏移原点：axis=Y 时 X 范围偏移 point.X；axis=X 时 Y 范围偏移 point.Y
            // （原始坐标不变，仅匹配时减去偏移；区间匹配作用在区间轴上，统计计算与结果封装共用 SectionStatisticMath）
            double offset = isXAxis ? refY : refX;
            Func<double, bool> match = v => range.IsInRange(v - offset);

            if (!SectionStatisticMath.TryCompute(
                curve!.X,
                curve.Y,
                isXAxis,
                match,
                statistic,
                out double value,
                out double position,
                out string? error))
            {
                return ToolResult.Fail(error!);
            }

            return SectionStatisticMath.CreateResult(isXAxis, statistic, value, position);
        }

        /// <summary>
        /// 取组合输入中的参考点（首个含点的上游输入的首点；与输出节点/表达式工具首点语义一致）。
        /// </summary>
        /// <param name="context">执行上下文</param>
        /// <param name="x">参考点 X</param>
        /// <param name="y">参考点 Y</param>
        /// <returns>是否找到参考点</returns>
        private static bool TryGetReferencePoint(ToolExecutionContext context, out double x, out double y)
        {
            foreach (NodeOutput input in context.Inputs)
            {
                if (input.Points is { Count: > 0 })
                {
                    x = input.Points[0].X;
                    y = input.Points[0].Y;
                    return true;
                }
            }

            x = 0;
            y = 0;
            return false;
        }
    }
}
