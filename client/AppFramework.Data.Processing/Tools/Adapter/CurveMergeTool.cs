using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Adapter
{
    /// <summary>
    /// 曲线合并工具（输入适配器分区）。把多条上游曲线合并为一条，支撑
    /// 「一个数据源由多段曲线拼接」的场景（如虚位工程三段式：去程 = Go1 ⊕ Go2）。
    /// 输入：多个上游曲线（数据源/输入适配器）；输出：合并后的单条曲线。
    /// 参数：mergeMode(Concatenate 顺序拼接 / SortMerge 按 X 排序合并 / Overwrite 重叠段覆盖)、
    /// deduplicateTolerance(X 重合容差，默认 0；仅 SortMerge/Overwrite 生效)。
    /// </summary>
    public sealed class CurveMergeTool : IDataProcessingTool
    {
        /// <inheritdoc />
        public string ToolId => "Curve.Merge";

        /// <inheritdoc />
        public string DisplayName => "曲线合并";

        /// <inheritdoc />
        public string Description =>
            "把多条上游曲线合并为一条。参数：mergeMode=合并方式(Concatenate 顺序拼接/SortMerge 按X排序合并/Overwrite 重叠段覆盖)、deduplicateTolerance=X重合容差(默认0，仅排序/覆盖模式生效)";

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.InputAdapter;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Curve;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => new([DataKind.Curve], 0);

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            // 按 InputIds 顺序收集全部非空曲线（保留来源序号用于 Overwrite 覆盖语义）
            List<(double[] X, double[] Y)> curves = [];
            for (int i = 0; i < context.Inputs.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CurveData? curve = context.GetInputCurve(i);
                if (curve is not null && !curve.IsEmpty)
                {
                    curves.Add((curve.X, curve.Y));
                }
            }

            if (curves.Count == 0)
            {
                return ToolResult.Fail("上游未提供有效曲线输入（需连接至少一条数据源/输入适配器曲线）");
            }

            string mergeMode = GetString(context, "mergeMode", "Concatenate");
            double tolerance = GetDouble(context, "deduplicateTolerance", 0.0);
            if (tolerance < 0)
            {
                tolerance = 0;
            }

            List<double> xs = new();
            List<double> ys = new();

            if (string.Equals(mergeMode, "Concatenate", StringComparison.OrdinalIgnoreCase))
            {
                // 顺序拼接：按上游顺序直接追加所有点（不去重、不排序）
                foreach ((double[] x, double[] y) in curves)
                {
                    for (int i = 0; i < x.Length; i++)
                    {
                        xs.Add(x[i]);
                        ys.Add(y[i]);
                    }
                }
            }
            else
            {
                // 排序合并 / 重叠段覆盖：汇总全部点（带来源序号），按 X（覆盖模式再按来源）排序后按容差去重
                bool overwrite = string.Equals(mergeMode, "Overwrite", StringComparison.OrdinalIgnoreCase);
                List<(double X, double Y, int Src, int Order)> points = [];
                int order = 0;
                for (int src = 0; src < curves.Count; src++)
                {
                    (double[] x, double[] y) = curves[src];
                    for (int i = 0; i < x.Length; i++)
                    {
                        points.Add((x[i], y[i], src, order++));
                    }
                }

                IOrderedEnumerable<(double X, double Y, int Src, int Order)> sorted = overwrite
                    ? points.OrderBy(p => p.X).ThenBy(p => p.Src).ThenBy(p => p.Order)
                    : points.OrderBy(p => p.X).ThenBy(p => p.Order);

                List<(double X, double Y, int Src, int Order)> kept = [];
                foreach ((double X, double Y, int Src, int Order) point in sorted)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (kept.Count > 0 && Math.Abs(point.X - kept[^1].X) <= tolerance)
                    {
                        // 落入容差窗口：覆盖模式保留来源更靠后的点，排序合并保留后到点
                        kept[^1] = point;
                    }
                    else
                    {
                        kept.Add(point);
                    }
                }

                foreach ((double x, double y, _, _) in kept)
                {
                    xs.Add(x);
                    ys.Add(y);
                }
            }

            if (xs.Count == 0)
            {
                return ToolResult.Fail("合并后曲线为空");
            }

            CurveData output = new(xs.ToArray(), ys.ToArray());
            return ToolResult.Success(null, output);
        }

        private static double GetDouble(ToolExecutionContext context, string name, double defaultValue)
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

        private static string GetString(ToolExecutionContext context, string name, string defaultValue)
        {
            if (context.Parameters.TryGetValue(name, out object? value) && value is not null)
            {
                return value.ToString() ?? defaultValue;
            }

            return defaultValue;
        }
    }
}
