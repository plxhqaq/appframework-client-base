using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Data.Processing.Tools.Geometry
{
    /// <summary>
    /// 坐标取值工具（算法处理分区，最近点查找）。覆盖旧 GetXByYInGo/Back、GetYByXInGo/Back 共 4 种 TestType
    /// （Go/Back 由不同的数据源分支区分）。
    /// 参数：queryAxis(查询轴=目标值所在的轴："Y"=由Y查X并输出X，"X"=由X查Y并输出Y)、targetValue(目标值)。
    /// 只按目标值找最近点，不设区间限定（区间限定是区间统计工具的语义）。
    /// 语义与旧 GetXValueByNearestYFromMin/GetYValueByNearestXFromMin 一致：
    /// 在曲线上查找距离目标值最近的数据点，输出对应另一轴的值。
    /// 输出：Value=另一轴坐标；Points 含命中点坐标（供输出节点 X/Y 轴判定与曲线标注）。
    /// </summary>
    public sealed class GetCoordinateTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.Interpolate";

        /// <inheritdoc />
        public string DisplayName => "坐标取值（最近点）";

        /// <inheritdoc />
        public string Description => "按目标值查找最近数据点并输出另一轴坐标。参数：queryAxis=查询轴(目标值所在的轴，Y=由Y查X输出X、X=由X查Y输出Y)、targetValue=目标值。输出另一轴坐标(Points含命中点)";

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

            // queryAxis 是「查询轴」= 目标值所在的轴，输出轴恒为另一轴：
            // Y → 在 Y 上找距目标值最近的点、输出该点 X；X → 在 X 上找最近的点、输出该点 Y。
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
                        // 由 Y 查 X：找 Y 距目标最近的点，输出 X
                        (double X, double Y)? result = CurveMath.NearestXByY(x, y, targetValue);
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
                        // 由 X 查 Y：找 X 距目标最近的点，输出 Y
                        (double X, double Y)? result = CurveMath.NearestYByX(x, y, targetValue);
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
    }
}
