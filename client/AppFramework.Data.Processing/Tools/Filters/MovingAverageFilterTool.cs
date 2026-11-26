using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Filters
{
    /// <summary>
    /// 移动平均滤波工具（输入适配器分区）。仅对 Y 值滤波，X 保持不变；窗口自动奇数化；
    /// 首/末点保持原值，边界按实际窗口大小平均。
    /// 覆盖旧 SmoothFilterType.MovingAverage。
    /// 输入：上游节点的曲线输出；输出：滤波后曲线。
    /// 参数：windowSize(int=3，奇数)、times(int=1，滤波次数)。
    /// </summary>
    public sealed class MovingAverageFilterTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Filter.MovingAverage";

        /// <inheritdoc />
        public string DisplayName => "移动平均滤波";

        /// <inheritdoc />
        public string Description => "滑动窗口平均滤波（仅对Y滤波）。参数：windowSize=窗口大小(奇数,默认3)、times=滤波次数(默认1)";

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
            if (!TryGetCurve(context, out CurveData? curve, out ToolResult? fail))
            {
                return fail!;
            }

            int windowSize = GetInt(context, "windowSize", 3);
            int times = GetInt(context, "times", 1);
            if (times < 1) times = 1;

            double[] x = curve!.X;
            double[] y = curve.Y;

            // 迭代滤波
            double[] current = y;
            for (int t = 0; t < times; t++)
            {
                current = MovingAverageCore(x, current, windowSize);
                cancellationToken.ThrowIfCancellationRequested();
            }

            // 滤波不增删点：时间轴原样继承（老程序存盘曲线的时间列不能丢）
            CurveData output = new(x, current, curve.Time);
            return ToolResult.Success(null, output);
        }

        private static double[] MovingAverageCore(double[] x, double[] y, int windowSize)
        {
            int count = y.Length;
            if (count <= windowSize)
            {
                return y;
            }

            // 确保窗口大小为奇数
            if (windowSize % 2 == 0)
            {
                windowSize++;
            }

            int halfWindow = windowSize / 2;
            double[] smoothed = new double[count];

            // 第一个点保持原值
            smoothed[0] = y[0];

            // 中间点：边界按实际窗口大小平均，仅对 Y 滤波
            for (int i = 1; i < count - 1; i++)
            {
                int start = Math.Max(0, i - halfWindow);
                int end = Math.Min(count - 1, i + halfWindow);

                double sumY = 0;
                for (int j = start; j <= end; j++)
                {
                    sumY += y[j];
                }

                smoothed[i] = sumY / (end - start + 1);
            }

            // 最后一个点保持原值
            smoothed[count - 1] = y[count - 1];

            return smoothed;
        }

        /// <summary>
        /// 取上游曲线输入（多数工具的唯一输入；数据源/滤波节点的曲线输出）。
        /// 共享辅助方法，供各工具统一失败语义。
        /// </summary>
        internal static bool TryGetCurve(ToolExecutionContext context, out CurveData? curve, out ToolResult? fail)
        {
            curve = context.GetPrimaryCurve();
            fail = null;

            if (curve is null)
            {
                fail = ToolResult.Fail("上游未提供曲线输入（需连接数据源或滤波节点）");
                return false;
            }

            if (curve.IsEmpty)
            {
                fail = ToolResult.Fail("输入曲线为空");
                return false;
            }

            return true;
        }

        internal static int GetInt(ToolExecutionContext context, string name, int defaultValue)
        {
            if (context.Parameters.TryGetValue(name, out object? value) && value is not null)
            {
                if (value is int i) return i;
                if (value is long l) return (int)l;
                if (value is double d) return (int)d;
                if (int.TryParse(value.ToString(), out int parsed)) return parsed;
            }

            return defaultValue;
        }

        internal static double GetDouble(ToolExecutionContext context, string name, double defaultValue)
        {
            if (context.Parameters.TryGetValue(name, out object? value) && value is not null)
            {
                if (value is double d) return d;
                if (value is int i) return i;
                if (value is long l) return l;
                if (double.TryParse(value.ToString(), out double parsed)) return parsed;
            }

            return defaultValue;
        }

        internal static string GetString(ToolExecutionContext context, string name, string defaultValue)
        {
            if (context.Parameters.TryGetValue(name, out object? value) && value is not null)
            {
                return value.ToString() ?? defaultValue;
            }

            return defaultValue;
        }
    }
}
