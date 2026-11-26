using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Data.Processing.Tools.Geometry
{
    /// <summary>
    /// 坐标取值增强工具（算法处理分区，最近点查找 + 参考点偏移）。
    /// 输入约束：1 点（参考点，通常来自拐点/局部极值/坐标取值类工具）+ 1 曲线；
    /// 以参考点为首点参考原点做查找目标偏移（对齐旧程序 AddOffset 语义）：
    /// queryAxis=Y（由 Y 查 X）时实际目标 = point.Y + targetValue；
    /// queryAxis=X（由 X 查 Y）时实际目标 = point.X + targetValue。
    /// 参数：queryAxis(查询轴=目标值所在的轴："Y"=由Y查X并输出X，"X"=由X查Y并输出Y)、
    /// targetValue(相对参考点的目标值)。
    /// 只按目标值找最近点，不设区间限定（区间限定是区间统计增强工具的语义）。
    /// 输出：Value=另一轴坐标；Points 含命中点坐标；输出均为原始曲线坐标（不做反变换）。
    /// </summary>
    public sealed class GetCoordinateEnhancedTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.CoordinateEnhanced";

        /// <inheritdoc />
        public string DisplayName => "坐标取值增强";

        /// <inheritdoc />
        public string Description => "以参考点(点类型上游首点)为原点偏移目标值，查找最近数据点并输出另一轴坐标。参数：queryAxis=查询轴(目标值所在的轴，Y=由Y查X输出X、X=由X查Y输出Y)、targetValue=相对参考点的目标值(如10表示参考点坐标+10)。需连接1个点+1条曲线";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Algorithm;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Points;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Combination(DataKind.Points, DataKind.Curve);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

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

            // queryAxis 是「查询轴」= 目标值所在的轴，输出轴恒为另一轴；
            // 目标值按参考点对应轴偏移：查 Y 就偏 refY，查 X 就偏 refX。
            string queryAxis = MovingAverageFilterTool.GetString(context, "queryAxis", "Y");
            double targetValue = MovingAverageFilterTool.GetDouble(context, "targetValue", double.NaN);
            if (double.IsNaN(targetValue))
            {
                return ToolResult.Fail("targetValue 参数缺失或非数值");
            }

            double[] x = curve!.X;
            double[] y = curve.Y;

            cancellationToken.ThrowIfCancellationRequested();

            switch (queryAxis.ToUpperInvariant())
            {
                case "Y":
                    {
                        // 由 Y 查 X：目标值以参考点 Y 为偏移原点
                        (double X, double Y)? result = CurveMath.NearestXByY(x, y, refY + targetValue);
                        if (result is null)
                        {
                            return ToolResult.Fail("未找到最近点");
                        }

                        return ToolResult.Success(result.Value.X, outputs: new Dictionary<string, object?>
                        {
                            ["X"] = result.Value.X,
                            ["Y"] = result.Value.Y
                        }, points: [new CurvePoint(result.Value.X, result.Value.Y)]);
                    }

                case "X":
                    {
                        // 由 X 查 Y：目标值以参考点 X 为偏移原点
                        (double X, double Y)? result = CurveMath.NearestYByX(x, y, refX + targetValue);
                        if (result is null)
                        {
                            return ToolResult.Fail("未找到最近点");
                        }

                        return ToolResult.Success(result.Value.Y, outputs: new Dictionary<string, object?>
                        {
                            ["X"] = result.Value.X,
                            ["Y"] = result.Value.Y
                        }, points: [new CurvePoint(result.Value.X, result.Value.Y)]);
                    }

                default:
                    return ToolResult.Fail($"不支持的 queryAxis：{queryAxis}（仅支持 X/Y）");
            }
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
