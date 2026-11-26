using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Filters
{
    /// <summary>
    /// 一阶低通滤波工具（输入适配器分区）。公式 y[n] = α·x[n] + (1-α)·y[n-1]，仅对 Y 滤波。
    /// 覆盖旧 SmoothFilterType.FirstOrderLowPass。
    /// 输入：上游节点的曲线输出；输出：滤波后曲线。
    /// 参数：alpha(double=0.2，0~1，越小滤波越强)、times(int=1)。
    /// </summary>
    public sealed class LowPassFilterTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Filter.LowPass";

        /// <inheritdoc />
        public string DisplayName => "一阶低通滤波";

        /// <inheritdoc />
        public string Description => "一阶模拟量低通滤波 y[n]=α·x[n]+(1-α)·y[n-1]（仅对Y滤波）。参数：alpha=滤波系数(默认0.2)、times=滤波次数(默认1)";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.InputAdapter;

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

            double alpha = MovingAverageFilterTool.GetDouble(context, "alpha", 0.2);
            int times = MovingAverageFilterTool.GetInt(context, "times", 1);
            if (times < 1) times = 1;

            double[] x = curve!.X;
            double[] current = curve.Y;

            for (int t = 0; t < times; t++)
            {
                current = LowPassCore(current, alpha);
                cancellationToken.ThrowIfCancellationRequested();
            }

            // 滤波不增删点：时间轴原样继承（老程序存盘曲线的时间列不能丢）
            CurveData output = new(x, current, curve.Time);
            return ToolResult.Success(null, output);
        }

        private static double[] LowPassCore(double[] y, double alpha)
        {
            int count = y.Length;
            double[] smoothed = new double[count];

            // 第一个点保持不变
            double lastY = y[0];
            smoothed[0] = lastY;

            // y[n] = α·x[n] + (1-α)·y[n-1]
            for (int i = 1; i < count; i++)
            {
                lastY = alpha * y[i] + (1 - alpha) * lastY;
                smoothed[i] = lastY;
            }

            return smoothed;
        }
    }
}
