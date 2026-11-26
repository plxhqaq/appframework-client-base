using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Data.Processing.Tools.Correction
{
    /// <summary>
    /// 值校正工具（数据校正分区）。对上游数值输出应用校正后向下游传递；
    /// 单上游（Value）/单下游。校正方式：None 不校正 / Offset(v+B) / Scale(v*K) / Linear(v*K+B) /
    /// Auto（使用数据链编辑器中拟合固化的校正参数）。
    /// 输入：上游节点的数值输出；输出：校正后的数值。
    /// 参数：mode(string="Linear")、k(double=1)、b(double=0)；Auto 方式读取固化参数 resolvedMode/resolvedK/resolvedB。
    /// </summary>
    public sealed class ValueCorrectionTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Correct.Value";

        /// <inheritdoc />
        public string DisplayName => "值校正";

        /// <inheritdoc />
        public string Description => "对数值结果应用校正。方式：None 不校正 / Offset(v+B) / Scale(v*K) / Linear(v*K+B) / Auto（使用编辑器中拟合固化的校正参数）。参数：mode、k、b";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Correction;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Value;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Single(DataKind.Value);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            double? input = null;
            foreach (NodeOutput upstream in context.Inputs)
            {
                if (upstream.Value.HasValue)
                {
                    input = upstream.Value;
                    break;
                }
            }

            if (!input.HasValue)
            {
                return ToolResult.Fail("上游未提供数值输入（需连接算法输出）");
            }

            string mode = MovingAverageFilterTool.GetString(context, "mode", "Linear");
            double k;
            double b;

            if (string.Equals(mode, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                string resolvedMode = MovingAverageFilterTool.GetString(context, CorrectionAutoFit.ModeKey, string.Empty);
                if (string.IsNullOrWhiteSpace(resolvedMode))
                {
                    return ToolResult.Fail("自动校正未完成：请在数据链编辑器中输入测量值与目标值完成拟合");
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

            return ToolResult.Success(input.Value * k + b);
        }
    }
}
