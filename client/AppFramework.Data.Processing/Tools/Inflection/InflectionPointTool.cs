using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Python;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Data.Processing.Tools.Inflection
{
    /// <summary>
    /// 拐点检测工具（算法处理分区）。覆盖旧 GetInflectionPointConcave/ConvexInGo/Back、
    /// GetDescendingInflectionPointConcave/ConvexInGo/Back 共 8 种 TestType
    /// （Go/Back 由不同的数据源分支区分）。
    /// 算法：安全梯度 → 阈值分离大小端 → 阈值过滤定位拐点；下降沿通过 Y 轴镜像转化为上升沿。
    /// 梯度分离默认 Otsu；配置 PythonPath 后走 GMM（对齐老程序），不可用/失败自动回退 Otsu。
    /// 参数：concavity("Concave"=凹/"Convex"=凸)、descending(bool=false，下降沿)、
    /// range(可选，X 限定区间如 "[0,5]"）、yRange(可选，Y 限定区间）。
    /// 输出：Value=拐点 X 值；Points 含拐点坐标（供输出节点 X/Y 轴判定与曲线标注）；Outputs 含 "X"/"Y"。
    /// </summary>
    public sealed class InflectionPointTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.InflectionPoint";

        /// <inheritdoc />
        public string DisplayName => "拐点检测";

        /// <inheritdoc />
        public string Description => "梯度+阈值分离定位拐点(凹/凸,支持下降沿)。梯度分离默认Otsu，配置PythonPath后走GMM(对齐老程序)。参数：concavity=Concave/Convex、descending=是否下降沿(默认false)、range=可选X限定区间、yRange=可选Y限定区间。输出拐点X(Points含拐点坐标)";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Algorithm;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Points;

        private readonly IThresholdSeparator _separator;

        /// <param name="separator">梯度阈值分离器（GMM/Otsu 裁决，DI 注入）</param>
        public InflectionPointTool(IThresholdSeparator separator)
        {
            _separator = separator;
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

            string concavity = MovingAverageFilterTool.GetString(context, "concavity", "Convex");
            bool descending = MovingAverageFilterTool.GetInt(context, "descending", 0) != 0
                || string.Equals(MovingAverageFilterTool.GetString(context, "descending", "false"), "true", StringComparison.OrdinalIgnoreCase);
            string rangeStr = MovingAverageFilterTool.GetString(context, "range", string.Empty);
            string yRangeStr = MovingAverageFilterTool.GetString(context, "yRange", string.Empty);

            bool isConvex = concavity.Equals("Convex", StringComparison.OrdinalIgnoreCase);
            if (!isConvex && !concavity.Equals("Concave", StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Fail($"不支持的 concavity：{concavity}（仅支持 Concave/Convex）");
            }

            // 默认全域
            double xMin = double.MinValue, xMax = double.MaxValue;
            double yMin = double.MinValue, yMax = double.MaxValue;

            // 取第一段范围作为限定区间（与旧实现 xr.First() 语义一致）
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

            (int Index, double X, double Y)? result = CurveMath.FindInflectionInRange(
                isConvex, descending, curve!.X, curve.Y, xMin, xMax, yMin, yMax, _separator.GetSeparator());

            if (result is null)
            {
                return ToolResult.Fail("未找到拐点");
            }

            return ToolResult.Success(result.Value.X, outputs: new Dictionary<string, object?>
            {
                ["X"] = result.Value.X,
                ["Y"] = result.Value.Y
            }, points: [new CurvePoint(result.Value.X, result.Value.Y)]);
        }
    }
}
