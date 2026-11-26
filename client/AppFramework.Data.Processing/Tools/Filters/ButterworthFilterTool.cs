using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Filters
{
    /// <summary>
    /// 二阶巴特沃斯低通滤波工具（输入适配器分区）。双二阶差分方程，仅对 Y 滤波。
    /// 覆盖旧 SmoothFilterType.SecondOrderButterworth。
    /// 输入：上游节点的曲线输出；输出：滤波后曲线。
    /// 参数：cutoffFrequency(double=10，Hz)、sampleRate(double=1000，Hz)、times(int=1)。
    /// </summary>
    public sealed class ButterworthFilterTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Filter.Butterworth";

        /// <inheritdoc />
        public string DisplayName => "二阶巴特沃斯滤波";

        /// <inheritdoc />
        public string Description => "二阶巴特沃斯低通滤波（仅对Y滤波）。参数：cutoffFrequency=截止频率Hz(默认10)、sampleRate=采样率Hz(默认1000)、times=滤波次数(默认1)"
        ;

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

            double cutoffFrequency = MovingAverageFilterTool.GetDouble(context, "cutoffFrequency", 10.0);
            double sampleRate = MovingAverageFilterTool.GetDouble(context, "sampleRate", 1000.0);
            int times = MovingAverageFilterTool.GetInt(context, "times", 1);
            if (times < 1) times = 1;

            if (sampleRate <= 0)
            {
                return ToolResult.Fail("sampleRate 必须大于 0");
            }

            if (cutoffFrequency <= 0 || cutoffFrequency >= sampleRate / 2.0)
            {
                return ToolResult.Fail($"cutoffFrequency 必须在 (0, {sampleRate / 2.0}) 范围内");
            }

            double[] x = curve!.X;
            double[] current = curve.Y;

            for (int t = 0; t < times; t++)
            {
                current = ButterworthCore(current, cutoffFrequency, sampleRate);
                cancellationToken.ThrowIfCancellationRequested();
            }

            // 滤波不增删点：时间轴原样继承（老程序存盘曲线的时间列不能丢）
            CurveData output = new(x, current, curve.Time);
            return ToolResult.Success(null, output);
        }

        private static double[] ButterworthCore(double[] y, double cutoffFrequency, double sampleRate)
        {
            int count = y.Length;
            double[] smoothed = new double[count];

            // 归一化截止频率与双二阶系数
            double nyquistFrequency = sampleRate / 2.0;
            double normalizedCutoff = cutoffFrequency / nyquistFrequency;
            double wc = Math.Tan(Math.PI * normalizedCutoff);
            double wc2 = wc * wc;
            double sqrt2 = Math.Sqrt(2.0);

            double denominator = 1.0 + sqrt2 * wc + wc2;
            double b0 = wc2 / denominator;
            double b1 = 2.0 * wc2 / denominator;
            double b2 = wc2 / denominator;
            double a1 = (-2.0 * (wc2 - 1.0)) / denominator;
            double a2 = (1.0 - sqrt2 * wc + wc2) / denominator;

            // 延迟单元初始化（以首点为初态）
            double x1 = y[0], x2 = y[0];
            double y1 = y[0], y2 = y[0];
            smoothed[0] = y[0];

            // 差分方程：y[n] = b0·x[n] + b1·x[n-1] + b2·x[n-2] - a1·y[n-1] - a2·y[n-2]
            for (int i = 1; i < count; i++)
            {
                double x0 = y[i];
                double y0 = b0 * x0 + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                smoothed[i] = y0;

                x2 = x1;
                x1 = x0;
                y2 = y1;
                y1 = y0;
            }

            return smoothed;
        }
    }
}
