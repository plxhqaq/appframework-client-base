using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Data.Processing.Tools.Statistics
{
    /// <summary>
    /// 区间统计工具（算法处理分区）。覆盖旧 GetMax/Min/Average X/Y InGo/Back 共 12 种 TestType
    /// （Go/Back 由不同的数据源分支区分）。
    /// 参数：axis("Y"=在X区间统计Y值，"X"=在Y区间统计X值)、statistic(统计项)、
    /// range(统计区间，范围字符串如 "[0,5]"，可多段；axis=Y 时为 X 区间，axis=X 时为 Y 区间)。
    /// 统计项：Max/Min/MaxAbs/First/Last 输出定位点 Points（供输出节点 X/Y 轴判定与曲线标注）；
    /// Average/Median/PeakToPeak/StdDev/RMS/AbsAverage/CV/Integral/Slope/Count 输出值类型。
    /// </summary>
    public sealed class SectionStatisticsTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.SectionStatistics";

        /// <inheritdoc />
        public string DisplayName => "区间统计";

        /// <inheritdoc />
        public string Description => "区间统计。参数：axis=Y(在X区间统计Y)或X(在Y区间统计X)、statistic=统计项、range=统计区间范围字符串(如\"[0,5]\",可多段)。statistic=Max/Min/MaxAbs/First/Last输出定位点Points(供输出节点选X/Y轴)；Average/Median/PeakToPeak/StdDev/RMS/AbsAverage/CV/Integral/Slope/Count输出值";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Algorithm;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Points;

        /// <inheritdoc />
        public DataKind ResolveOutputKind(IReadOnlyDictionary<string, object?> parameters)
        {
            object? raw = parameters.TryGetValue("statistic", out object? value) ? value : null;
            string statistic = raw?.ToString() ?? "Max";
            return SectionStatisticMath.IsLocatedStatistic(statistic) ? DataKind.Points : DataKind.Value;
        }

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Single(DataKind.Curve);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            if (!MovingAverageFilterTool.TryGetCurve(context, out CurveData? curve, out ToolResult? fail))
            {
                return fail!;
            }

            string axis = MovingAverageFilterTool.GetString(context, "axis", "Y");
            string statistic = MovingAverageFilterTool.GetString(context, "statistic", "Max");
            string rangeStr = MovingAverageFilterTool.GetString(context, "range", string.Empty);

            RangeCollection range = RangeCollection.Parse(rangeStr);
            if (range.IsEmpty)
            {
                return ToolResult.Fail("range 参数缺失或格式不正确（如 \"[0,5]\"）");
            }

            if (!SectionStatisticMath.TryResolveAxis(axis, out bool isXAxis, out string? axisError))
            {
                return ToolResult.Fail(axisError!);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 区间匹配作用在区间轴上（axis=Y 匹配 X、axis=X 匹配 Y），统计计算与结果封装共用 SectionStatisticMath
            if (!SectionStatisticMath.TryCompute(
                curve!.X,
                curve.Y,
                isXAxis,
                range.IsInRange,
                statistic,
                out double value,
                out double position,
                out string? error))
            {
                return ToolResult.Fail(error!);
            }

            return SectionStatisticMath.CreateResult(isXAxis, statistic, value, position);
        }
    }
}
