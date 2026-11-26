using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Rendering.Charts
{
    /// <summary>
    /// 按曲线数据计算轴的「自适应范围」（<see cref="CaseChartSpec.AutoScaleRange"/> 为 true 时使用）。
    /// <para>
    /// 为什么必须自适应：老程序把 X 轴固定在 -5~180、Y 轴固定在 -150~150，曲线一旦超出这个默认区间
    /// （不同档案的行程/量程差别很大）就会被<b>裁掉</b>，导出的截图只剩中间一段。批量导出的截图要求
    /// 「一眼看到整条曲线」，因此这里按真实数据取范围并留少量留白。
    /// </para>
    /// <para>
    /// 留白规则：区间宽度的 5%；若数据不跨零，则边界不越过 0（扭矩/角度都是从 0 起的量，
    /// 强行留到负半轴会让曲线贴着底边）。数据为空/非法时返回 false，由调用方回退到规格里的固定范围。
    /// </para>
    /// </summary>
    public static class CaseChartAutoRange
    {
        /// <summary>留白比例（占区间宽度的比例）</summary>
        private const double PadRatio = 0.05d;

        /// <summary>区间宽度为 0 时的最小留白</summary>
        private const double MinPad = 1d;

        /// <summary>
        /// 尝试按曲线数据算出轴范围。
        /// </summary>
        /// <param name="curves">曲线集合（数据缺失的曲线自动跳过）</param>
        /// <param name="xMin">X 下限</param>
        /// <param name="xMax">X 上限</param>
        /// <param name="yMin">Y 下限</param>
        /// <param name="yMax">Y 上限</param>
        /// <returns>至少有一个有效点时返回 true；否则 false（调用方使用固定范围）</returns>
        public static bool TryCompute(
            IReadOnlyList<CaseChartCurveData>? curves,
            out double xMin,
            out double xMax,
            out double yMin,
            out double yMax)
        {
            bool hasData = false;
            double dataXMin = double.MaxValue;
            double dataXMax = double.MinValue;
            double dataYMin = double.MaxValue;
            double dataYMax = double.MinValue;

            foreach (CaseChartCurveData item in curves ?? [])
            {
                if (item.Data is null || item.Data.IsEmpty)
                {
                    continue;
                }

                for (int i = 0; i < item.Data.Count; i++)
                {
                    double x = item.Data.X[i];
                    double y = item.Data.Y[i];
                    if (!IsUsable(x) || !IsUsable(y))
                    {
                        continue;
                    }

                    hasData = true;
                    dataXMin = Math.Min(dataXMin, x);
                    dataXMax = Math.Max(dataXMax, x);
                    dataYMin = Math.Min(dataYMin, y);
                    dataYMax = Math.Max(dataYMax, y);
                }
            }

            if (!hasData)
            {
                xMin = xMax = yMin = yMax = 0d;
                return false;
            }

            (xMin, xMax) = Expand(dataXMin, dataXMax);
            (yMin, yMax) = Expand(dataYMin, dataYMax);
            return true;
        }

        private static (double Min, double Max) Expand(double min, double max)
        {
            double span = max - min;
            double pad = span > 0 ? span * PadRatio : Math.Max(MinPad, Math.Abs(max) * PadRatio);
            double lower = min - pad;
            double upper = max + pad;

            // 数据不跨零时不把边界推过 0：曲线从 0 起的量贴着底边才像老程序的图
            if (min >= 0 && lower < 0)
            {
                lower = 0;
            }

            if (max <= 0 && upper > 0)
            {
                upper = 0;
            }

            return (lower, upper);
        }

        /// <summary>过滤 NaN / ±Infinity（坏数据点不能把轴范围撑成 Infinity，否则整张图变空白）</summary>
        private static bool IsUsable(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
