using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Data.Processing.Tools.Segmentation
{
    /// <summary>
    /// Otsu 阈值分割工具（算法处理分区；旧 InflectionPointAnalysis.SeparateByOtsu 独立化）。
    /// 对曲线 Y 值做 Otsu 大津法分割，输出类间方差最大化的分割阈值。
    /// 参数：range(可选，X 限定区间，仅区间内数据参与统计)。
    /// 输出：分割阈值（阈值为统计量而非曲线真实点，保持纯数值输出，不产出点集）。
    /// </summary>
    public sealed class OtsuThresholdTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.OtsuThreshold";

        /// <inheritdoc />
        public string DisplayName => "Otsu阈值分割";

        /// <inheritdoc />
        public string Description => "对曲线Y值做Otsu大津法分割,输出类间方差最大化阈值。参数：range=可选X限定区间(仅区间内数据参与统计)"
        ;

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Algorithm;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Value;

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

            string rangeStr = MovingAverageFilterTool.GetString(context, "range", string.Empty);
            double[] y = curve!.Y;

            // 可选限定区间
            if (!string.IsNullOrWhiteSpace(rangeStr))
            {
                RangeCollection range = RangeCollection.Parse(rangeStr);
                if (range.IsEmpty)
                {
                    return ToolResult.Fail("range 参数格式不正确（如 \"[0,5]\"）");
                }

                double[] x = curve.X;
                int count = 0;
                double[] buffer = new double[y.Length];
                for (int i = 0; i < y.Length; i++)
                {
                    if (range.IsInRange(x[i]))
                    {
                        buffer[count++] = y[i];
                    }
                }

                if (count == 0)
                {
                    return ToolResult.Fail("限定区间内无数据点");
                }

                y = new double[count];
                Array.Copy(buffer, y, count);
            }

            cancellationToken.ThrowIfCancellationRequested();

            double threshold = CurveMath.OtsuThreshold(y);
            return ToolResult.Success(threshold);
        }
    }
}
