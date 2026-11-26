using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Data.Processing.Tools.Inflection
{
    /// <summary>
    /// 局部极值工具（算法处理分区）。覆盖旧 GetLocalExtremaValley/PeakInGo/Back 共 4 种 TestType
    /// （Go/Back 由不同的数据源分支区分）。
    /// 算法：单点峰/谷 + 平顶/平底扫描 → 峰高/谷深评分取主峰/主谷 → 无峰谷回退全局极值。
    /// 参数：type("Peak"=峰/"Valley"=谷)、range(可选，X 限定区间)、yRange(可选，Y 限定区间)。
    /// 输出：Value=极值点 X 值；Points 含极值点坐标（供输出节点 X/Y 轴判定与曲线标注）；Outputs 含 "X"/"Y"。
    /// </summary>
    public sealed class LocalExtremaTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.LocalExtrema";

        /// <inheritdoc />
        public string DisplayName => "局部极值（峰/谷）";

        /// <inheritdoc />
        public string Description => "局部峰/谷检测(含平顶峰谷,主峰谷评分,回退全局极值)。参数：type=Peak/Valley、range=可选X限定区间、yRange=可选Y限定区间。输出极值点X(Points含极值点坐标)";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Algorithm;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Points;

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

            string type = MovingAverageFilterTool.GetString(context, "type", "Peak");
            string rangeStr = MovingAverageFilterTool.GetString(context, "range", string.Empty);
            string yRangeStr = MovingAverageFilterTool.GetString(context, "yRange", string.Empty);

            double xMin = double.MinValue, xMax = double.MaxValue;
            double yMin = double.MinValue, yMax = double.MaxValue;

            RangeCollection xRange = RangeCollection.Parse(rangeStr);
            if (!xRange.IsEmpty)
            {
                xMin = xRange.Segments[0].Low;
                xMax = xRange.Segments[0].High;
            }

            RangeCollection yRange = RangeCollection.Parse(yRangeStr);
            if (!yRange.IsEmpty)
            {
                yMin = yRange.Segments[0].Low;
                yMax = yRange.Segments[0].High;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 提取限定区间内数据
            int[] indices = CurveMath.GetIndicesInXYRanges(curve!.X, curve.Y, xMin, xMax, yMin, yMax);
            if (indices.Length == 0)
            {
                return ToolResult.Fail("限定区间内无数据点");
            }

            double[] rangeY = new double[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                rangeY[i] = curve.Y[indices[i]];
            }

            bool isValley = type.Equals("Valley", StringComparison.OrdinalIgnoreCase);
            bool isPeak = type.Equals("Peak", StringComparison.OrdinalIgnoreCase);
            if (!isPeak && !isValley)
            {
                return ToolResult.Fail($"不支持的 type：{type}（仅支持 Peak/Valley）");
            }

            int localIdx = isValley
                ? CurveMath.FindLocalMinima(rangeY)
                : CurveMath.FindLocalMaxima(rangeY);

            if (localIdx < 0 || localIdx >= indices.Length)
            {
                return ToolResult.Fail("未找到极值点");
            }

            int origIdx = indices[localIdx];
            double x = curve.X[origIdx];
            double y = curve.Y[origIdx];

            return ToolResult.Success(x, outputs: new Dictionary<string, object?>
            {
                ["X"] = x,
                ["Y"] = y
            }, points: [new CurvePoint(x, y)]);
        }
    }
}
