using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Correction
{
    /// <summary>
    /// 数据校正共享数学库（静态，纯函数）。
    /// 提供预设方式解析、最小二乘拟合（偏移/比例/线性三候选按 RMSE 取优）、
    /// 标定数据解析（值序列/点序列）与曲线配对等自动校正支撑。
    /// </summary>
    internal static class CorrectionMath
    {
        #region 预设方式

        /// <summary>
        /// 将预设校正方式解析为 (K, B)：None→(1,0)、Offset→(1,b)、Scale→(k,0)、
        /// 其余（Linear 及未知值兜底）→(k,b)。
        /// </summary>
        public static (double K, double B) ResolvePreset(string mode, double k, double b)
        {
            return mode switch
            {
                "None" => (1.0, 0.0),
                "Offset" => (1.0, b),
                "Scale" => (k, 0.0),
                _ => (k, b)
            };
        }

        #endregion

        #region 拟合

        /// <summary>
        /// 偏移拟合：k=1，b=mean(t−m)。
        /// </summary>
        public static (double K, double B) FitOffset(double[] measured, double[] target)
        {
            double sum = 0;
            for (int i = 0; i < measured.Length; i++)
            {
                sum += target[i] - measured[i];
            }

            return (1.0, sum / measured.Length);
        }

        /// <summary>
        /// 比例拟合：k=Σ(t·m)/Σm²，b=0；Σm²≈0 时视为无效候选。
        /// </summary>
        public static (double K, double B)? FitScale(double[] measured, double[] target)
        {
            double sumMM = 0;
            double sumTM = 0;
            for (int i = 0; i < measured.Length; i++)
            {
                sumMM += measured[i] * measured[i];
                sumTM += target[i] * measured[i];
            }

            if (Math.Abs(sumMM) < 1e-12)
            {
                return null;
            }

            return (sumTM / sumMM, 0.0);
        }

        /// <summary>
        /// 线性最小二乘拟合：k=(nΣmt−ΣmΣt)/(nΣm²−(Σm)²)，b=(Σt−kΣm)/n；
        /// 分母≈0（测量值方差为零）或目标值方差≈0（目标为常量，线性退化为常数函数）时视为无效候选。
        /// </summary>
        public static (double K, double B)? FitLinear(double[] measured, double[] target)
        {
            int n = measured.Length;
            double sumM = 0;
            double sumT = 0;
            double sumMM = 0;
            double sumMT = 0;
            double sumTT = 0;
            for (int i = 0; i < n; i++)
            {
                double m = measured[i];
                double t = target[i];
                sumM += m;
                sumT += t;
                sumMM += m * m;
                sumMT += m * t;
                sumTT += t * t;
            }

            double denominator = n * sumMM - sumM * sumM;
            if (Math.Abs(denominator) < 1e-12)
            {
                return null;
            }

            double targetVariance = n * sumTT - sumT * sumT;
            if (targetVariance < 1e-12 * Math.Max(1.0, n * sumTT))
            {
                return null;
            }

            double k = (n * sumMT - sumM * sumT) / denominator;
            double b = (sumT - k * sumM) / n;
            return (k, b);
        }

        /// <summary>
        /// 计算均方根误差 RMSE = sqrt(mean((m·k+b−t)²))。
        /// </summary>
        public static double Rmse(double[] measured, double[] target, double k, double b)
        {
            double sum = 0;
            for (int i = 0; i < measured.Length; i++)
            {
                double residual = measured[i] * k + b - target[i];
                sum += residual * residual;
            }

            return Math.Sqrt(sum / measured.Length);
        }

        /// <summary>
        /// 自动拟合：按 偏移→比例→线性 顺序评估有效候选，取 RMSE 最小者；
        /// 仅 RMSE 严格更小才替换（平局取更简单方式）；无有效候选返回 null。
        /// 返回值含胜出方式名（Offset/Scale/Linear），供编辑器固化校正方式。
        /// </summary>
        public static (string Mode, double K, double B)? BestFit(double[] measured, double[] target)
        {
            if (measured.Length == 0 || measured.Length != target.Length)
            {
                return null;
            }

            (string Mode, double K, double B)? best = null;
            double bestRmse = double.MaxValue;

            void Consider(string mode, (double K, double B)? candidate)
            {
                if (candidate is not { } fit)
                {
                    return;
                }

                double rmse = Rmse(measured, target, fit.K, fit.B);
                if (rmse < bestRmse)
                {
                    best = (mode, fit.K, fit.B);
                    bestRmse = rmse;
                }
            }

            Consider("Offset", FitOffset(measured, target));
            Consider("Scale", FitScale(measured, target));
            Consider("Linear", FitLinear(measured, target));

            return best;
        }

        #endregion

        #region 文本解析

        /// <summary>
        /// 解析数值序列（分隔符：逗号/分号/空白；InvariantCulture）。
        /// </summary>
        public static bool TryParseValues(string? text, [NotNullWhen(true)] out double[]? values)
        {
            values = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string[] parts = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return false;
            }

            double[] parsed = new double[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[i]))
                {
                    return false;
                }
            }

            values = parsed;
            return true;
        }

        /// <summary>
        /// 解析点序列（行分隔：分号/换行；列分隔：逗号/空白；每行恰两个数值，如 "x1,y1;x2,y2"）。
        /// </summary>
        public static bool TryParsePoints(string? text, [NotNullWhen(true)] out (double X, double Y)[]? points)
        {
            points = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string[] rows = text.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (rows.Length == 0)
            {
                return false;
            }

            List<(double X, double Y)> parsed = new(rows.Length);
            foreach (string row in rows)
            {
                string[] columns = row.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (columns.Length != 2
                    || !double.TryParse(columns[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                    || !double.TryParse(columns[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
                {
                    return false;
                }

                parsed.Add((x, y));
            }

            points = [.. parsed];
            return true;
        }

        #endregion

        #region 曲线配对

        /// <summary>
        /// 构建实测/目标曲线的 Y 值配对：两条曲线点数一致时按索引配对；
        /// 否则以目标曲线 X 为基准对实测曲线线性插值配对（超出实测 X 范围的目标点跳过）。
        /// </summary>
        public static void BuildCurvePairs(CurveData measure, CurveData target,
            out double[] measuredY, out double[] targetY)
        {
            if (measure.Count == target.Count)
            {
                measuredY = measure.Y;
                targetY = target.Y;
                return;
            }

            List<double> measured = [];
            List<double> targetValues = [];
            for (int i = 0; i < target.Count; i++)
            {
                double? interpolated = InterpolateY(measure.X, measure.Y, target.X[i]);
                if (interpolated.HasValue)
                {
                    measured.Add(interpolated.Value);
                    targetValues.Add(target.Y[i]);
                }
            }

            measuredY = [.. measured];
            targetY = [.. targetValues];
        }

        /// <summary>
        /// 多条实测曲线与单条目标曲线配对：逐条实测曲线与目标曲线配对（规则同
        /// <see cref="BuildCurvePairs"/>），结果依次拼接为统一序列。
        /// </summary>
        public static void BuildCurvePairsMulti(IReadOnlyList<CurveData> measures, CurveData target,
            out double[] measuredY, out double[] targetY)
        {
            List<double> measured = [];
            List<double> targetValues = [];
            foreach (CurveData measure in measures)
            {
                BuildCurvePairs(measure, target, out double[] pairMeasured, out double[] pairTarget);
                measured.AddRange(pairMeasured);
                targetValues.AddRange(pairTarget);
            }

            measuredY = [.. measured];
            targetY = [.. targetValues];
        }

        /// <summary>
        /// 在按 X 升序分布的数据上线性插值求 Y；查询 X 超出数据范围时返回 null。
        /// </summary>
        private static double? InterpolateY(double[] xs, double[] ys, double queryX)
        {
            if (xs.Length == 0)
            {
                return null;
            }

            if (queryX < xs[0] || queryX > xs[^1])
            {
                return null;
            }

            int low = 0;
            int high = xs.Length - 1;
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                if (xs[mid] <= queryX)
                {
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            double span = xs[high] - xs[low];
            if (Math.Abs(span) < 1e-12)
            {
                return ys[low];
            }

            double ratio = (queryX - xs[low]) / span;
            return ys[low] + ratio * (ys[high] - ys[low]);
        }

        #endregion
    }
}
