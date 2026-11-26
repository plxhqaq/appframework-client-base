using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Data.Processing.Tools.Correction
{
    /// <summary>
    /// 曲线校正工具（数据校正分区）。对上游曲线逐轴应用校正后向下游传递；
    /// 单上游（Curve）/单下游。校正方式（X/Y 各自独立）：None 不校正 / Offset(v+B) / Scale(v*K) / Linear(v*K+B) /
    /// Auto（使用数据链编辑器中拟合固化的校正参数）。
    /// 输入：上游节点的曲线输出；输出：校正后的曲线（X/Y 点数与顺序不变）。
    /// 参数：xMode(string="None")、xK/xB(double=1/0)、mode(string="Linear")、k/b(double=1/0)；
    /// Auto 方式读固化参数：Y 轴 resolvedMode/resolvedK/resolvedB，X 轴 resolvedXMode/resolvedXK/resolvedXB。
    /// </summary>
    public sealed class CurveCorrectionTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Correct.Curve";

        /// <inheritdoc />
        public string DisplayName => "曲线校正";

        /// <inheritdoc />
        public string Description => "对曲线 X/Y 值分别应用校正（两轴独立设置）。方式：None 不校正 / Offset(v+B) / Scale(v*K) / Linear(v*K+B) / Auto（使用编辑器中拟合固化的校正参数；X/Y 两轴均按目标曲线与实测曲线文件拟合）。参数：xMode、xK、xB、mode、k、b";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Correction;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Curve;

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

            string mode = MovingAverageFilterTool.GetString(context, "mode", "Linear");
            double k;
            double b;

            if (string.Equals(mode, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                string resolvedMode = MovingAverageFilterTool.GetString(context, CorrectionAutoFit.ModeKey, string.Empty);
                if (string.IsNullOrWhiteSpace(resolvedMode))
                {
                    return ToolResult.Fail("自动校正未完成：请在数据链编辑器中完成曲线拟合");
                }

                (k, b) = CorrectionMath.ResolvePreset(resolvedMode,
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.KKey, 1.0),
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.BKey, 0.0));
            }
            else
            {
                (k, b) = CorrectionMath.ResolvePreset(mode,
                    MovingAverageFilterTool.GetDouble(context, "k", 1.0),
                    MovingAverageFilterTool.GetDouble(context, "b", 0.0));
            }

            // X 轴校正默认 None：存量档案没有 xMode 键，读默认值即保持「X 不动」的旧行为
            string xMode = MovingAverageFilterTool.GetString(context, "xMode", "None");
            double xk;
            double xb;

            if (string.Equals(xMode, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                string resolvedXMode = MovingAverageFilterTool.GetString(context, CorrectionAutoFit.XModeKey, string.Empty);
                if (string.IsNullOrWhiteSpace(resolvedXMode))
                {
                    return ToolResult.Fail("自动校正未完成：请在数据链编辑器中选择 X 轴目标曲线与实测曲线文件完成拟合");
                }

                (xk, xb) = CorrectionMath.ResolvePreset(resolvedXMode,
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.XKKey, 1.0),
                    MovingAverageFilterTool.GetDouble(context, CorrectionAutoFit.XBKey, 0.0));
            }
            else
            {
                (xk, xb) = CorrectionMath.ResolvePreset(xMode,
                    MovingAverageFilterTool.GetDouble(context, "xK", 1.0),
                    MovingAverageFilterTool.GetDouble(context, "xB", 0.0));
            }

            double[] x = curve!.X;
            double[] y = curve.Y;

            // X 为恒等校正时直接复用上游数组：大曲线（数十万点）下不做无意义的一整份拷贝
            bool xIdentity = xk == 1.0 && xb == 0.0;
            double[] correctedX = xIdentity ? x : new double[x.Length];
            double[] correctedY = new double[y.Length];
            for (int i = 0; i < y.Length; i++)
            {
                // X 校正不重排序、不改点数：逐点换算后仍按原顺序与 Y 一一对应
                if (!xIdentity)
                {
                    correctedX[i] = x[i] * xk + xb;
                }

                correctedY[i] = y[i] * k + b;

                if ((i & 1023) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            // 校正不重排序、不改点数：时间轴原样继承
            return ToolResult.Success(null, new CurveData(correctedX, correctedY, curve.Time));
        }
    }
}
