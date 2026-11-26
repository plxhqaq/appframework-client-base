using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Statistics
{
    /// <summary>
    /// 区间统计计算器（区间统计 / 区间统计增强共用，静态纯函数）。
    ///
    /// 采样语义（axis 决定主值与定位）：axis=Y（在 X 区间统计 Y）按 match(x) 匹配，主值=Y、定位=X；
    /// axis=X（在 Y 区间统计 X）按 match(y) 匹配，主值=X、定位=Y。
    ///
    /// 统计项：
    /// 带定位点（输出 Points，供输出节点 X/Y 轴判定与曲线标注）：Max/Min（取最后一个极值，与旧程序一致）、MaxAbs、First、Last；
    /// 纯数值（输出 Value）：Average、Median、PeakToPeak、StdDev（样本 n-1）、RMS、AbsAverage、
    /// CV（变异系数 %）、Integral（梯形法，跨区间段断开）、Slope（最小二乘）、Count。
    /// </summary>
    internal static class SectionStatisticMath
    {
        /// <summary>带定位点的统计项（输出 Points）</summary>
        private static readonly HashSet<string> LocatedStatistics = new(StringComparer.OrdinalIgnoreCase)
        {
            "Max",
            "Min",
            "MaxAbs",
            "First",
            "Last"
        };

        /// <summary>统计项是否带定位点（Max/Min/MaxAbs/First/Last）</summary>
        public static bool IsLocatedStatistic(string statistic) => LocatedStatistics.Contains(statistic);

        /// <summary>解析 axis 参数：Y=false（在 X 区间统计 Y）、X=true（在 Y 区间统计 X）</summary>
        public static bool TryResolveAxis(string axis, out bool isXAxis, out string? error)
        {
            error = null;
            switch (axis.ToUpperInvariant())
            {
                case "Y":
                    isXAxis = false;
                    return true;

                case "X":
                    isXAxis = true;
                    return true;

                default:
                    isXAxis = false;
                    error = $"不支持的 axis：{axis}（仅支持 X/Y）";
                    return false;
            }
        }

        /// <summary>
        /// 结果封装：带定位点统计输出 Points（主值 + X/Y 输出键 + 定位点），其余输出纯数值。
        /// 轴映射：axis=Y（isXAxis=false）时主值在 Y、定位在 X；axis=X 时主值在 X、定位在 Y。
        /// </summary>
        public static ToolResult CreateResult(bool isXAxis, string statistic, double value, double position)
        {
            if (!IsLocatedStatistic(statistic))
            {
                return ToolResult.Success(value);
            }

            double pointX = isXAxis ? value : position;
            double pointY = isXAxis ? position : value;
            Dictionary<string, object?> outputs = new()
            {
                ["X"] = pointX,
                ["Y"] = pointY
            };
            return ToolResult.Success(value, outputs: outputs, points: [new CurvePoint(pointX, pointY)]);
        }

        /// <summary>
        /// 计算区间统计：无命中点或统计前提不满足时返回 false 并给出错误信息。
        /// 定位语义：axis=Y 时定位为 X、axis=X 时定位为 Y；纯数值统计的 position 输出 0。
        /// </summary>
        /// <param name="x">曲线 X 数组</param>
        /// <param name="y">曲线 Y 数组</param>
        /// <param name="isXAxis">true=在 Y 区间统计 X；false=在 X 区间统计 Y</param>
        /// <param name="match">区间匹配谓词（作用在区间轴值上）</param>
        /// <param name="statistic">统计项名称（不区分大小写）</param>
        /// <param name="value">统计主值</param>
        /// <param name="position">定位坐标（仅带定位点统计有效）</param>
        /// <param name="error">失败原因</param>
        public static bool TryCompute(
            double[] x,
            double[] y,
            bool isXAxis,
            Func<double, bool> match,
            string statistic,
            out double value,
            out double position,
            out string? error)
        {
            value = 0;
            position = 0;
            error = null;

            // 采样：主值 = 统计对象轴，定位 = 另一轴（区间匹配作用在定位轴上）；索引保留供积分跨段断开
            int count = 0;
            for (int i = 0; i < x.Length; i++)
            {
                if (match(isXAxis ? y[i] : x[i]))
                {
                    count++;
                }
            }

            if (count == 0)
            {
                error = "区间内无数据点";
                return false;
            }

            double[] values = new double[count];
            double[] positions = new double[count];
            int[] indices = new int[count];
            int k = 0;
            for (int i = 0; i < x.Length; i++)
            {
                double axisValue = isXAxis ? y[i] : x[i];
                if (match(axisValue))
                {
                    values[k] = isXAxis ? x[i] : y[i];
                    positions[k] = axisValue;
                    indices[k] = i;
                    k++;
                }
            }

            switch (statistic.ToUpperInvariant())
            {
                case "MAX":
                    {
                        // >= 取最后一个最大值（与旧程序一致）
                        double best = double.MinValue;
                        for (int i = 0; i < count; i++)
                        {
                            if (values[i] >= best)
                            {
                                best = values[i];
                                position = positions[i];
                            }
                        }
                        value = best;
                        return true;
                    }

                case "MIN":
                    {
                        // <= 取最后一个最小值（与旧程序一致）
                        double best = double.MaxValue;
                        for (int i = 0; i < count; i++)
                        {
                            if (values[i] <= best)
                            {
                                best = values[i];
                                position = positions[i];
                            }
                        }
                        value = best;
                        return true;
                    }

                case "MAXABS":
                    {
                        // 绝对值最大（保留原值符号，取最后一个）
                        double best = -1;
                        for (int i = 0; i < count; i++)
                        {
                            double abs = Math.Abs(values[i]);
                            if (abs >= best)
                            {
                                best = abs;
                                value = values[i];
                                position = positions[i];
                            }
                        }
                        return true;
                    }

                case "FIRST":
                    {
                        value = values[0];
                        position = positions[0];
                        return true;
                    }

                case "LAST":
                    {
                        value = values[^1];
                        position = positions[^1];
                        return true;
                    }

                case "AVERAGE":
                    {
                        double sum = 0;
                        for (int i = 0; i < count; i++)
                        {
                            sum += values[i];
                        }
                        value = sum / count;
                        return true;
                    }

                case "MEDIAN":
                    {
                        double[] sorted = [.. values];
                        Array.Sort(sorted);
                        int middle = count / 2;
                        value = count % 2 == 1
                            ? sorted[middle]
                            : (sorted[middle - 1] + sorted[middle]) / 2.0;
                        return true;
                    }

                case "PEAKTOPEAK":
                    {
                        double max = double.MinValue;
                        double min = double.MaxValue;
                        for (int i = 0; i < count; i++)
                        {
                            max = Math.Max(max, values[i]);
                            min = Math.Min(min, values[i]);
                        }
                        value = max - min;
                        return true;
                    }

                case "STDDEV":
                    {
                        if (count < 2)
                        {
                            error = "区间内数据点不足，标准差至少需要 2 个点";
                            return false;
                        }
                        value = GetSampleStdDev(values, count);
                        return true;
                    }

                case "RMS":
                    {
                        double sumSquares = 0;
                        for (int i = 0; i < count; i++)
                        {
                            sumSquares += values[i] * values[i];
                        }
                        value = Math.Sqrt(sumSquares / count);
                        return true;
                    }

                case "ABSAVERAGE":
                    {
                        double sum = 0;
                        for (int i = 0; i < count; i++)
                        {
                            sum += Math.Abs(values[i]);
                        }
                        value = sum / count;
                        return true;
                    }

                case "CV":
                    {
                        if (count < 2)
                        {
                            error = "区间内数据点不足，变异系数至少需要 2 个点";
                            return false;
                        }
                        double sum = 0;
                        for (int i = 0; i < count; i++)
                        {
                            sum += values[i];
                        }
                        double mean = sum / count;
                        if (mean == 0)
                        {
                            error = "变异系数要求区间内平均值非零";
                            return false;
                        }
                        value = GetSampleStdDev(values, count) / Math.Abs(mean) * 100.0;
                        return true;
                    }

                case "INTEGRAL":
                    {
                        if (count < 2)
                        {
                            error = "区间内数据点不足，曲线积分至少需要 2 个点";
                            return false;
                        }
                        // 梯形法沿采样顺序累加；多段区间在段间断开（不跨间隙积分）
                        double area = 0;
                        for (int i = 1; i < count; i++)
                        {
                            if (indices[i] == indices[i - 1] + 1)
                            {
                                area += (positions[i] - positions[i - 1]) * (values[i] + values[i - 1]) / 2.0;
                            }
                        }
                        value = area;
                        return true;
                    }

                case "SLOPE":
                    {
                        if (count < 2)
                        {
                            error = "区间内数据点不足，线性斜率至少需要 2 个点";
                            return false;
                        }
                        // 最小二乘拟合 value = k * position + b 的斜率 k
                        double positionMean = 0;
                        double valueMean = 0;
                        for (int i = 0; i < count; i++)
                        {
                            positionMean += positions[i];
                            valueMean += values[i];
                        }
                        positionMean /= count;
                        valueMean /= count;

                        double covariance = 0;
                        double variance = 0;
                        for (int i = 0; i < count; i++)
                        {
                            double dp = positions[i] - positionMean;
                            covariance += dp * (values[i] - valueMean);
                            variance += dp * dp;
                        }
                        if (variance == 0)
                        {
                            error = "线性斜率要求区间内定位坐标有变化";
                            return false;
                        }
                        value = covariance / variance;
                        return true;
                    }

                case "COUNT":
                    {
                        value = count;
                        return true;
                    }

                default:
                    error = $"不支持的 statistic：{statistic}";
                    return false;
            }
        }

        /// <summary>样本标准差（n-1；调用前保证 count >= 2）</summary>
        private static double GetSampleStdDev(double[] values, int count)
        {
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                sum += values[i];
            }
            double mean = sum / count;

            double sumSquares = 0;
            for (int i = 0; i < count; i++)
            {
                double diff = values[i] - mean;
                sumSquares += diff * diff;
            }
            return Math.Sqrt(sumSquares / (count - 1));
        }
    }
}
