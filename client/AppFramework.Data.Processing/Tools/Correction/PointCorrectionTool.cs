using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Data.Processing.Tools.Correction
{
    /// <summary>
    /// 点校正工具（数据校正分区）。对上游点集输出的每个点逐轴应用校正（X/Y 独立设置）后向下游传递；
    /// 单上游（Points）/单下游。校正方式：None 不校正 / Offset(v+B) / Scale(v*K) / Linear(v*K+B) /
    /// Auto（使用数据链编辑器中拟合固化的校正参数，X/Y 轴各自映射）。
    /// 输入：上游节点的点集输出；输出：校正后的点集（Time 保留）。
    /// 参数：xMode/yMode(string="Linear")、xK/xB/yK/yB(double=1/0)；Auto 方式读取固化参数
    /// resolvedXMode/resolvedXK/resolvedXB 与 resolvedYMode/resolvedYK/resolvedYB。
    /// </summary>
    public sealed class PointCorrectionTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Correct.Point";

        /// <inheritdoc />
        public string DisplayName => "点校正";

        /// <inheritdoc />
        public string Description => "对点集逐点校正（X/Y 轴独立设置）。方式：None 不校正 / Offset(v+B) / Scale(v*K) / Linear(v*K+B) / Auto（使用编辑器中拟合固化的校正参数）。参数：xMode、xK、xB、yMode、yK、yB";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Correction;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Points;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Single(DataKind.Points);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<CurvePoint>? input = null;
            foreach (NodeOutput upstream in context.Inputs)
            {
                if (upstream.Points is { Count: > 0 })
                {
                    input = upstream.Points;
                    break;
                }
            }

            if (input is null)
            {
                return ToolResult.Fail("上游未提供点集输入（需连接找点类算法）");
            }

            string xMode = MovingAverageFilterTool.GetString(context, "xMode", "Linear");
            string yMode = MovingAverageFilterTool.GetString(context, "yMode", "Linear");
            (double K, double B) xCorrection;
            (double K, double B) yCorrection;

            if (string.Equals(xMode, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                string resolvedXMode = MovingAverageFilterTool.GetString(context, CorrectionAutoFit.XModeKey, string.Empty);
                if (string.IsNullOrWhiteSpace(resolvedXMode))
                {
                    return ToolResult.Fail("自动校正未完成：请在数据链编辑器中输入测量点与目标点完成拟合");
                }

                xCorrection = CorrectionMath.ResolvePreset(resolvedXMode,
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.XKKey, 1.0),
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.XBKey, 0.0));
            }
            else
            {
                xCorrection = CorrectionMath.ResolvePreset(xMode,
                    MovingAverageFilterTool.GetDouble(context, "xK", 1.0),
                    MovingAverageFilterTool.GetDouble(context, "xB", 0.0));
            }

            if (string.Equals(yMode, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                string resolvedYMode = MovingAverageFilterTool.GetString(context, CorrectionAutoFit.YModeKey, string.Empty);
                if (string.IsNullOrWhiteSpace(resolvedYMode))
                {
                    return ToolResult.Fail("自动校正未完成：请在数据链编辑器中输入测量点与目标点完成拟合");
                }

                yCorrection = CorrectionMath.ResolvePreset(resolvedYMode,
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.YKKey, 1.0),
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.YBKey, 0.0));
            }
            else
            {
                yCorrection = CorrectionMath.ResolvePreset(yMode,
                    MovingAverageFilterTool.GetDouble(context, "yK", 1.0),
                    MovingAverageFilterTool.GetDouble(context, "yB", 0.0));
            }

            List<CurvePoint> corrected = new(input.Count);
            for (int i = 0; i < input.Count; i++)
            {
                CurvePoint point = input[i];
                corrected.Add(new CurvePoint(
                    point.X * xCorrection.K + xCorrection.B,
                    point.Y * yCorrection.K + yCorrection.B,
                    point.Time));

                if ((i & 1023) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            return ToolResult.Success(null, points: corrected);
        }
    }
}
