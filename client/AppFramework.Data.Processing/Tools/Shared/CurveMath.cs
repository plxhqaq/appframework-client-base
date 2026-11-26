using System.Globalization;
using AppFramework.Core.Collections;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Expression;
using Flee.PublicTypes;

namespace AppFramework.Data.Processing.Tools.Shared
{
    /// <summary>
    /// 曲线数学算法库（静态，纯函数）。
    /// 算法移植自旧程序 ArchiveHelp.cs / InflectionPointAnalysis.cs / CurveFilterUtils.cs，
    /// 保持公式与边界条件一致；实现统一使用 double[] + for 循环（O(n) 或 O(n·w)），不做 List 拷贝。
    /// 差异说明：旧程序拐点检测的梯度阈值分离使用 Accord.NET GMM，此处以纯 C# 直方图 Otsu 等价替代
    /// （避免引入 Accord/OpenCvSharp 依赖；Otsu 同为单峰谷双类分割，边界行为一致）。
    /// </summary>
    public static class CurveMath
    {
        #region 区间索引定位

        /// <summary>
        /// 取得 x/y 数据中同时满足指定范围的索引
        /// </summary>
        public static int[] GetIndicesInXYRanges(double[] x, double[] y, double xStart, double xEnd, double yStart, double yEnd)
        {
            if (x.Length != y.Length)
            {
                throw new ArgumentException("x/y 长度必须一致");
            }

            int count = 0;
            int[] buffer = new int[x.Length];

            for (int i = 0; i < x.Length; i++)
            {
                if (x[i] >= xStart && x[i] <= xEnd && y[i] >= yStart && y[i] <= yEnd)
                {
                    buffer[count++] = i;
                }
            }

            int[] indices = new int[count];
            Array.Copy(buffer, indices, count);
            return indices;
        }

        /// <summary>
        /// 判断值是否在闭区间内
        /// </summary>
        public static bool IsInClosedRange(double value, double min, double max)
        {
            return value >= min && value <= max;
        }

        #endregion

        #region 区间极值 / 均值

        /// <summary>
        /// 在 X 满足 range 的点中查找 Y 最大值（>= 比较保证取最后一个最大值，与旧程序一致）
        /// </summary>
        /// <returns>(yMax, xAtYMax)；无命中点返回 null</returns>
        public static (double Y, double X)? SectionMaxYByX(double[] x, double[] y, Func<double, bool> xMatch)
        {
            double yMax = double.MinValue;
            double xAtMax = 0;
            int index = -1;

            for (int i = 0; i < x.Length; i++)
            {
                if (xMatch(x[i]) && y[i] >= yMax)
                {
                    yMax = y[i];
                    xAtMax = x[i];
                    index = i;
                }
            }

            return index < 0 ? null : (yMax, xAtMax);
        }

        /// <summary>
        /// 在 X 满足 range 的点中查找 Y 最小值（<= 比较保证取最后一个最小值，与旧程序一致）
        /// </summary>
        public static (double Y, double X)? SectionMinYByX(double[] x, double[] y, Func<double, bool> xMatch)
        {
            double yMin = double.MaxValue;
            double xAtMin = 0;
            int index = -1;

            for (int i = 0; i < x.Length; i++)
            {
                if (xMatch(x[i]) && y[i] <= yMin)
                {
                    yMin = y[i];
                    xAtMin = x[i];
                    index = i;
                }
            }

            return index < 0 ? null : (yMin, xAtMin);
        }

        /// <summary>
        /// 计算 X 满足 range 的点上 Y 的平均值
        /// </summary>
        public static double? SectionAverageYByX(double[] x, double[] y, Func<double, bool> xMatch)
        {
            double sum = 0;
            int count = 0;

            for (int i = 0; i < x.Length; i++)
            {
                if (xMatch(x[i]))
                {
                    sum += y[i];
                    count++;
                }
            }

            return count == 0 ? null : sum / count;
        }

        /// <summary>
        /// 在 Y 满足 range 的点中查找 X 最大值
        /// </summary>
        public static (double X, double Y)? SectionMaxXByY(double[] x, double[] y, Func<double, bool> yMatch)
        {
            double xMax = double.MinValue;
            double yAtMax = 0;
            int index = -1;

            for (int i = 0; i < y.Length; i++)
            {
                if (yMatch(y[i]) && x[i] >= xMax)
                {
                    xMax = x[i];
                    yAtMax = y[i];
                    index = i;
                }
            }

            return index < 0 ? null : (xMax, yAtMax);
        }

        /// <summary>
        /// 在 Y 满足 range 的点中查找 X 最小值
        /// </summary>
        public static (double X, double Y)? SectionMinXByY(double[] x, double[] y, Func<double, bool> yMatch)
        {
            double xMin = double.MaxValue;
            double yAtMin = 0;
            int index = -1;

            for (int i = 0; i < y.Length; i++)
            {
                if (yMatch(y[i]) && x[i] <= xMin)
                {
                    xMin = x[i];
                    yAtMin = y[i];
                    index = i;
                }
            }

            return index < 0 ? null : (xMin, yAtMin);
        }

        /// <summary>
        /// 计算 Y 满足 range 的点上 X 的平均值
        /// </summary>
        public static double? SectionAverageXByY(double[] x, double[] y, Func<double, bool> yMatch)
        {
            double sum = 0;
            int count = 0;

            for (int i = 0; i < y.Length; i++)
            {
                if (yMatch(y[i]))
                {
                    sum += x[i];
                    count++;
                }
            }

            return count == 0 ? null : sum / count;
        }

        #endregion

        #region 最近值查找（GetCoordinate）

        /// <summary>
        /// 根据给定的 x 目标值，查找距离目标值最近的点的 y 值（对应旧 GetYValueByNearestXFromMin）
        /// </summary>
        /// <returns>(nearestX, correspondingY)</returns>
        public static (double X, double Y)? NearestYByX(double[] x, double[] y, double targetX)
        {
            if (x.Length == 0)
            {
                return null;
            }

            double minDistance = double.MaxValue;
            double nearestX = double.MinValue;
            double correspondingY = double.MinValue;

            for (int i = 0; i < x.Length; i++)
            {
                double distance = Math.Abs(x[i] - targetX);
                if (distance < minDistance)
                {
                    minDistance = distance;
                    nearestX = x[i];
                    correspondingY = y[i];
                }
            }

            return nearestX == double.MinValue ? null : (nearestX, correspondingY);
        }

        /// <summary>
        /// 根据给定的 y 目标值，查找距离目标值最近的点的 x 值（对应旧 GetXValueByNearestYFromMin）
        /// </summary>
        /// <returns>(nearestY, correspondingX)</returns>
        public static (double X, double Y)? NearestXByY(double[] x, double[] y, double targetY)
        {
            if (y.Length == 0)
            {
                return null;
            }

            double minDistance = double.MaxValue;
            double nearestY = double.MinValue;
            double correspondingX = double.MinValue;

            for (int i = 0; i < y.Length; i++)
            {
                double distance = Math.Abs(y[i] - targetY);
                if (distance < minDistance)
                {
                    minDistance = distance;
                    nearestY = y[i];
                    correspondingX = x[i];
                }
            }

            return nearestY == double.MinValue ? null : (correspondingX, nearestY);
        }

        #endregion

        #region 最大值位置查找

        /// <summary>
        /// 查找最后一个最大值的位置（对应旧 FindLastMaxPosition，去程/回程分界）
        /// </summary>
        public static int FindLastMaxPosition(double[] data)
        {
            if (data.Length == 0)
            {
                return -1;
            }

            double maxValue = double.MinValue;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] > maxValue)
                {
                    maxValue = data[i];
                }
            }

            for (int i = data.Length - 1; i >= 0; i--)
            {
                if (data[i] == maxValue)
                {
                    return i;
                }
            }

            return -1;
        }

        #endregion

        #region 安全梯度

        /// <summary>
        /// 安全计算梯度 dy/dx：中间点中心差分，边界点单侧差分；dx 接近 0 时自动退化为单侧差分或 NaN
        /// </summary>
        public static double[] SafeGradient(double[] y, double[] x)
        {
            int n = y.Length;
            double[] grad = new double[n];

            for (int i = 1; i < n - 1; i++)
            {
                double dx1 = x[i] - x[i - 1];
                double dx2 = x[i + 1] - x[i];

                if (Math.Abs(dx1) < 1e-10 && Math.Abs(dx2) < 1e-10)
                {
                    grad[i] = double.NaN;
                }
                else if (Math.Abs(dx1) < 1e-10)
                {
                    grad[i] = (y[i + 1] - y[i]) / dx2;
                }
                else if (Math.Abs(dx2) < 1e-10)
                {
                    grad[i] = (y[i] - y[i - 1]) / dx1;
                }
                else
                {
                    grad[i] = (y[i + 1] - y[i - 1]) / (dx1 + dx2);
                }
            }

            if (n > 1)
            {
                if (Math.Abs(x[1] - x[0]) > 1e-10)
                {
                    grad[0] = (y[1] - y[0]) / (x[1] - x[0]);
                }

                if (Math.Abs(x[n - 1] - x[n - 2]) > 1e-10)
                {
                    grad[n - 1] = (y[n - 1] - y[n - 2]) / (x[n - 1] - x[n - 2]);
                }
            }

            return grad;
        }

        #endregion

        #region Otsu 阈值（纯 C# 直方图实现）

        /// <summary>
        /// Otsu 大津法获取阈值（直方图单次统计，类间方差最大化）。
        /// 数据归一化到 0-255 的 256 级直方图后求最佳分割阈值，再映射回原始范围。
        /// </summary>
        public static double OtsuThreshold(double[] arr)
        {
            if (arr.Length == 0)
            {
                return 0;
            }

            double min = double.MaxValue;
            double max = double.MinValue;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] < min) min = arr[i];
                if (arr[i] > max) max = arr[i];
            }

            if (Math.Abs(max - min) < double.Epsilon)
            {
                return min;
            }

            // 归一化到 0-255 并统计直方图（单次遍历）
            int[] histogram = new int[256];
            double scale = 255.0 / (max - min);
            for (int i = 0; i < arr.Length; i++)
            {
                int bin = (int)Math.Round((arr[i] - min) * scale);
                if (bin < 0) bin = 0;
                if (bin > 255) bin = 255;
                histogram[bin]++;
            }

            // 类间方差最大化搜索最佳阈值
            int total = arr.Length;
            double sumAll = 0;
            for (int t = 0; t < 256; t++)
            {
                sumAll += t * histogram[t];
            }

            double sumBackground = 0;
            int weightBackground = 0;
            double maxVariance = -1;
            int bestThreshold = 0;

            for (int t = 0; t < 256; t++)
            {
                weightBackground += histogram[t];
                if (weightBackground == 0)
                {
                    continue;
                }

                int weightForeground = total - weightBackground;
                if (weightForeground == 0)
                {
                    break;
                }

                sumBackground += t * histogram[t];

                double meanBackground = sumBackground / weightBackground;
                double meanForeground = (sumAll - sumBackground) / weightForeground;
                double variance = (double)weightBackground * weightForeground
                    * (meanBackground - meanForeground) * (meanBackground - meanForeground);

                if (variance > maxVariance)
                {
                    maxVariance = variance;
                    bestThreshold = t;
                }
            }

            // 阈值映射回原始范围
            return bestThreshold / 255.0 * (max - min) + min;
        }

        #endregion

        #region 老程序 Otsu 等效（byte 量化 + 高斯平滑）

        /// <summary>OpenCV <c>FLT_EPSILON</c>：Otsu 搜索时跳过概率逼近 0/1 的切分点。</summary>
        private const double OtsuClassProbabilityEpsilon = 1.192092896e-07;

        /// <summary>
        /// 老程序 <c>InflectionPointAnalysis.SeparateByOtsu</c> 的等效实现：
        /// 归一化到 0-255（<b>截断取整</b>）→ <c>GaussianBlur(5×5, σ=1.5)</c> 平滑 → 8 位 Otsu →
        /// 阈值映射回原始量纲。
        /// <para>
        /// 与 <see cref="OtsuThreshold"/> 的差别：老程序先做 <c>(byte)</c> 截断量化再高斯平滑，平滑输出的
        /// 8 位取整引入了灰度量化误差，阈值可能差 1 个灰度级。小端二次分离等与老程序逐值对齐的位置必须用它。
        /// </para>
        /// </summary>
        public static double OtsuThresholdLegacy(double[] arr)
        {
            if (arr.Length == 0)
            {
                return 0;
            }

            double min = double.MaxValue;
            double max = double.MinValue;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] < min) min = arr[i];
                if (arr[i] > max) max = arr[i];
            }

            if (Math.Abs(max - min) < double.Epsilon)
            {
                return min;
            }

            // 老程序用 (byte) 强制转换（截断取整），不能用 Math.Round，否则直方图分布会偏移
            byte[] gray = new byte[arr.Length];
            double scale = 255.0 / (max - min);
            for (int i = 0; i < arr.Length; i++)
            {
                double value = (arr[i] - min) * scale;
                gray[i] = (byte)Math.Max(0, Math.Min(255, value));
            }

            byte[] blurred = GaussianBlurGray5(gray);

            // 8 位 Otsu（等价 OpenCV getThreshVal_Otsu_8u：按 q1/q2 概率夹逼跳过无效切分点）
            int[] histogram = new int[256];
            for (int i = 0; i < blurred.Length; i++)
            {
                histogram[blurred[i]]++;
            }

            double invCount = 1.0 / blurred.Length;
            double mu = 0;
            for (int i = 0; i < 256; i++)
            {
                mu += i * (double)histogram[i];
            }
            mu *= invCount;

            double mu1 = 0;
            double q1 = 0;
            double maxSigma = 0;
            int bestThreshold = 0;
            for (int t = 0; t < 256; t++)
            {
                double p = histogram[t] * invCount;
                mu1 *= q1;
                q1 += p;
                double q2 = 1.0 - q1;

                if (Math.Min(q1, q2) < OtsuClassProbabilityEpsilon ||
                    Math.Max(q1, q2) > 1.0 - OtsuClassProbabilityEpsilon)
                {
                    continue;
                }

                mu1 = (mu1 + t * p) / q1;
                double mu2 = (mu - q1 * mu1) / q2;
                double sigma = q1 * q2 * (mu1 - mu2) * (mu1 - mu2);
                if (sigma > maxSigma)
                {
                    maxSigma = sigma;
                    bestThreshold = t;
                }
            }

            return bestThreshold / 255.0 * (max - min) + min;
        }

        /// <summary>
        /// 一维 5 点高斯平滑（σ=1.5）。
        /// 老程序对 <c>Mat.FromArray(byte[])</c>（单行或单列灰度图）做 5×5 <c>GaussianBlur</c>，
        /// 另一个方向宽度为 1、边界反射后权重退化为恒等，故等效于沿序列的一维 5 点卷积。
        /// </summary>
        private static byte[] GaussianBlurGray5(byte[] src)
        {
            const int radius = 2;
            const double sigma = 1.5;

            // 等价 OpenCV getGaussianKernel：x = i - (n-1)/2，t = exp(-x²/(2σ²))，再按和归一化
            double[] kernel = new double[radius * 2 + 1];
            double kernelSum = 0;
            for (int i = 0; i < kernel.Length; i++)
            {
                double x = i - radius;
                kernel[i] = Math.Exp(-x * x / (2 * sigma * sigma));
                kernelSum += kernel[i];
            }
            for (int i = 0; i < kernel.Length; i++)
            {
                kernel[i] /= kernelSum;
            }

            byte[] dst = new byte[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                double acc = 0;
                for (int k = 0; k < kernel.Length; k++)
                {
                    acc += kernel[k] * src[Reflect101(i + k - radius, src.Length)];
                }

                // OpenCV 8 位输出：cvRound（就近取偶）后饱和到 [0,255]
                dst[i] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(acc)));
            }

            return dst;
        }

        /// <summary>OpenCV <c>BORDER_REFLECT_101</c>（gfedcb|abcdefgh|gfedcba）的索引映射。</summary>
        private static int Reflect101(int index, int length)
        {
            if (length <= 1)
            {
                return 0;
            }

            while (index < 0 || index >= length)
            {
                index = index < 0 ? -index : 2 * length - 2 - index;
            }

            return index;
        }

        #endregion

        #region 拐点检测

        /// <summary>
        /// 按阈值分离大小端索引（对应旧 FindIndexForBigPart）
        /// </summary>
        public static void SeparateByThreshold(double[] arr, double threshold, double tolerance, List<int> bigPart, List<int> smallPart)
        {
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] > threshold + tolerance)
                {
                    bigPart.Add(i);
                }
                else
                {
                    smallPart.Add(i);
                }
            }
        }

        /// <summary>
        /// 通过阈值过滤点，定位拐点索引（对应旧 FilterPointsByThreshold 完整逻辑）：
        /// 小端二次 Otsu 分离 → 均值比较判定凹凸 → 按 X 排序找断层 → 凸取最大/凹取最小。
        /// </summary>
        /// <param name="isConvex">是否寻找凸点</param>
        /// <param name="x">原始 X 数据</param>
        /// <param name="y">原始 Y 数据</param>
        /// <param name="bigPartIndices">梯度大端索引</param>
        /// <param name="smallPartIndices">梯度小端索引</param>
        /// <param name="splitThreshold">X 断层判定阈值</param>
        /// <param name="smallSplitThreshold">小端两线分离判定阈值</param>
        /// <returns>拐点在原始数据中的索引，未找到为 null</returns>
        public static int? FilterPointsByThreshold(
            bool isConvex,
            double[] x,
            double[] y,
            int[] bigPartIndices,
            int[] smallPartIndices,
            double splitThreshold = 0.5,
            double smallSplitThreshold = 5)
        {
            if (bigPartIndices.Length == 0)
            {
                return null;
            }

            int n = y.Length;

            // 过滤有效索引
            int bigCount = 0;
            for (int i = 0; i < bigPartIndices.Length; i++)
            {
                if (bigPartIndices[i] >= 0 && bigPartIndices[i] < n)
                {
                    bigPartIndices[bigCount++] = bigPartIndices[i];
                }
            }

            int smallCount = 0;
            for (int i = 0; i < smallPartIndices.Length; i++)
            {
                if (smallPartIndices[i] >= 0 && smallPartIndices[i] < n)
                {
                    smallPartIndices[smallCount++] = smallPartIndices[i];
                }
            }

            if (bigCount == 0)
            {
                return null;
            }

            // 小端二次 Otsu 分离（两条小端线时按凹凸选取）
            int[] finalSmall = new int[smallCount];
            Array.Copy(smallPartIndices, finalSmall, smallCount);

            if (smallCount > 0)
            {
                double[] smallY = new double[smallCount];
                for (int i = 0; i < smallCount; i++)
                {
                    smallY[i] = y[finalSmall[i]];
                }

                double smallThreshold = OtsuThresholdLegacy(smallY);

                double sumSmall1 = 0;
                int countSmall1 = 0;
                double sumSmall2 = 0;
                int countSmall2 = 0;
                for (int i = 0; i < smallCount; i++)
                {
                    if (smallY[i] > smallThreshold)
                    {
                        sumSmall1 += smallY[i];
                        countSmall1++;
                    }
                    else
                    {
                        sumSmall2 += smallY[i];
                        countSmall2++;
                    }
                }

                double meanSmall1 = countSmall1 > 0 ? sumSmall1 / countSmall1 : 0;
                double meanSmall2 = countSmall2 > 0 ? sumSmall2 / countSmall2 : 0;

                // 两条小端线
                if (Math.Abs(meanSmall1 - meanSmall2) >= smallSplitThreshold)
                {
                    List<int> selected = [];
                    for (int i = 0; i < smallCount; i++)
                    {
                        bool keep = isConvex ? smallY[i] > smallThreshold : smallY[i] <= smallThreshold;
                        if (keep)
                        {
                            selected.Add(finalSmall[i]);
                        }
                    }

                    finalSmall = [.. selected];
                }
            }

            // 判定凹凸：大端均值 < 小端均值为凸
            double sumBig = 0;
            for (int i = 0; i < bigCount; i++)
            {
                sumBig += y[bigPartIndices[i]];
            }
            double meanBig = sumBig / bigCount;

            double meanSmall;
            if (finalSmall.Length > 0)
            {
                double sumSmall = 0;
                for (int i = 0; i < finalSmall.Length; i++)
                {
                    sumSmall += y[finalSmall[i]];
                }
                meanSmall = sumSmall / finalSmall.Length;
            }
            else
            {
                meanSmall = meanBig;
            }

            isConvex = meanBig < meanSmall;

            // 按 X 排序大端索引
            int[] sortedBig = new int[bigCount];
            Array.Copy(bigPartIndices, sortedBig, bigCount);
            Array.Sort(sortedBig, (a, b) => x[a].CompareTo(x[b]));

            // 寻找 X 间断位置
            List<int> splitPositions = [];
            for (int i = 0; i < sortedBig.Length - 1; i++)
            {
                if (Math.Abs(x[sortedBig[i + 1]] - x[sortedBig[i]]) > splitThreshold)
                {
                    splitPositions.Add(i);
                }
            }

            // 无断层：凸取最大、凹取最小
            if (splitPositions.Count == 0)
            {
                int best = sortedBig[0];
                for (int i = 1; i < sortedBig.Length; i++)
                {
                    int idx = sortedBig[i];
                    if (isConvex ? y[idx] > y[best] : y[idx] < y[best])
                    {
                        best = idx;
                    }
                }

                return best;
            }

            // 凸曲线：第一个断层前取 y 最大；凹曲线：最后一个断层前取 y 最小（与旧程序 Take(splitPos+1) 一致）
            int splitPos = isConvex ? splitPositions[0] : splitPositions[^1];
            int candidateCount = splitPos + 1;
            int bestCandidate = sortedBig[0];
            for (int i = 1; i < candidateCount; i++)
            {
                int idx = sortedBig[i];
                if (isConvex ? y[idx] > y[bestCandidate] : y[idx] < y[bestCandidate])
                {
                    bestCandidate = idx;
                }
            }

            return bestCandidate;
        }

        /// <summary>
        /// 拐点检测主入口（对应旧 FindInflectionPoint）：
        /// 安全梯度计算 → 阈值分离大小端 → 阈值过滤定位拐点。
        /// 梯度分离默认走老程序口径的 Otsu（<see cref="OtsuThresholdLegacy"/>）；
        /// 可注入自定义分离器（如 Python GMM，与老程序实际调用保持一致）。
        /// </summary>
        /// <returns>拐点在原始数据中的索引，未找到为 null</returns>
        public static int? FindInflectionPoint(bool isConvex, double[] x, double[] y, Func<double[], double>? thresholdSeparator = null)
        {
            double[] slope = SafeGradient(y, x);

            // 剔除 NaN 梯度（dx≈0 处）。老程序把含 NaN 的完整数组直接喂 GMM——sklearn 会拒绝 NaN
            // 并抛异常，而实际档案的 X 单调，Normal 段不产生 NaN，故无 NaN 时两边结果一致；
            // 此处的剔除只是避免脏数据把整次计算打断。
            int validCount = 0;
            for (int i = 0; i < slope.Length; i++)
            {
                if (!double.IsNaN(slope[i]))
                {
                    validCount++;
                }
            }

            if (validCount == 0)
            {
                return null;
            }

            double[] validSlope = new double[validCount];
            int[] validIndices = new int[validCount];
            int cursor = 0;
            for (int i = 0; i < slope.Length; i++)
            {
                if (!double.IsNaN(slope[i]))
                {
                    validSlope[cursor] = slope[i];
                    validIndices[cursor] = i;
                    cursor++;
                }
            }

            double threshold = (thresholdSeparator ?? OtsuThresholdLegacy)(validSlope);

            List<int> bigPartList = [];
            List<int> smallPartList = [];
            SeparateByThreshold(validSlope, threshold, 1e-6, bigPartList, smallPartList);

            // 索引映射回原始数据
            int[] bigPart = new int[bigPartList.Count];
            for (int i = 0; i < bigPartList.Count; i++)
            {
                bigPart[i] = validIndices[bigPartList[i]];
            }

            int[] smallPart = new int[smallPartList.Count];
            for (int i = 0; i < smallPartList.Count; i++)
            {
                smallPart[i] = validIndices[smallPartList[i]];
            }

            return FilterPointsByThreshold(isConvex, x, y, bigPart, smallPart);
        }

        /// <summary>
        /// 在指定范围内查找拐点（对应旧 FindInflectionInSubarray：ExtractRange + FindInflectionInSubarray）
        /// </summary>
        /// <param name="thresholdSeparator">可选梯度阈值分离器（缺省 Otsu；如 Python GMM），透传至 FindInflectionPoint</param>
        /// <returns>拐点 (原始索引, X, Y)，未找到为 null</returns>
        public static (int Index, double X, double Y)? FindInflectionInRange(
            bool isConvex, bool descending, double[] x, double[] y,
            double xMin, double xMax, double yMin, double yMax,
            Func<double[], double>? thresholdSeparator = null)
        {
            int[] indices = GetIndicesInXYRanges(x, y, xMin, xMax, yMin, yMax);
            if (indices.Length == 0)
            {
                return null;
            }

            double[] rangeX = new double[indices.Length];
            double[] rangeY = new double[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                rangeX[i] = x[indices[i]];
                rangeY[i] = y[indices[i]];
            }

            // 下降沿：Y 轴镜像取反后转化为上升沿问题，凸凹语义反转（对应旧 FindInflectionInSubarrayDescending）
            double[] effectiveY = descending
                ? rangeY.Select(v => -v).ToArray()
                : rangeY;
            bool effectiveConvex = descending ? !isConvex : isConvex;

            int? localIdx = FindInflectionPoint(effectiveConvex, rangeX, effectiveY, thresholdSeparator);
            if (localIdx is null || localIdx.Value < 0 || localIdx.Value >= indices.Length)
            {
                return null;
            }

            int origIdx = indices[localIdx.Value];
            return (origIdx, x[origIdx], y[origIdx]);
        }

        #endregion

        #region 局部极值（峰谷）

        /// <summary>
        /// 查找局部最大值索引：普通单点峰 + 平顶峰；无峰时回退全局最大值；多峰时按峰高评分取主峰
        /// </summary>
        public static int FindLocalMaxima(double[] y)
        {
            int n = y.Length;
            if (n == 0)
            {
                return -1;
            }

            List<int> peaks = [];
            int i = 1;

            while (i < n - 1)
            {
                // 普通单点峰值
                if (y[i - 1] < y[i] && y[i] > y[i + 1])
                {
                    peaks.Add(i);
                    i += 1;
                    continue;
                }

                // 平顶峰值
                if (y[i - 1] < y[i] && y[i] == y[i + 1])
                {
                    int start = i;
                    int end = i + 1;

                    while (end < n - 1 && y[end] == y[start])
                    {
                        end++;
                    }

                    if (end < n && y[end] < y[start])
                    {
                        int center = (start + end - 1) / 2;
                        peaks.Add(center);
                    }

                    i = end;
                    continue;
                }

                i += 1;
            }

            if (peaks.Count == 0)
            {
                return IndexOfMax(y);
            }

            int? mainPeak = FindMainPeak(y, peaks);
            return mainPeak ?? IndexOfMax(y);
        }

        /// <summary>
        /// 查找局部最小值索引：普通单点谷 + 平底谷；无谷时回退全局最小值；多谷时按谷深评分取主谷
        /// </summary>
        public static int FindLocalMinima(double[] y)
        {
            int n = y.Length;
            if (n == 0)
            {
                return -1;
            }

            List<int> valleys = [];
            int i = 1;

            while (i < n - 1)
            {
                // 普通单点谷值
                if (y[i - 1] > y[i] && y[i] < y[i + 1])
                {
                    valleys.Add(i);
                    i += 1;
                    continue;
                }

                // 平底谷值
                if (y[i - 1] > y[i] && y[i] == y[i + 1])
                {
                    int start = i;
                    int end = i + 1;

                    while (end < n - 1 && y[end] == y[start])
                    {
                        end++;
                    }

                    if (end < n && y[end] > y[start])
                    {
                        int center = (start + end - 1) / 2;
                        valleys.Add(center);
                    }

                    i = end;
                    continue;
                }

                i += 1;
            }

            if (valleys.Count == 0)
            {
                return IndexOfMin(y);
            }

            int? mainValley = FindMainValley(y, valleys);
            return mainValley ?? IndexOfMin(y);
        }

        /// <summary>
        /// 主峰评分：向左右扩展边界，取局部最小值，峰高（y[p]-localMin）最大者为主峰
        /// </summary>
        public static int? FindMainPeak(double[] y, IList<int> peaks)
        {
            int n = y.Length;
            int? bestPeak = null;
            double bestScore = double.NegativeInfinity;

            foreach (int p in peaks)
            {
                if (p < 0 || p >= n)
                {
                    continue;
                }

                // 向左找边界（左侧递增）
                int left = p;
                while (left > 0 && y[left - 1] < y[left])
                {
                    left--;
                }

                // 向右找边界（右侧递减）
                int right = p;
                while (right < n - 1 && y[right + 1] < y[right])
                {
                    right++;
                }

                // 左右局部最小值
                double leftMin = MinOfRange(y, left, p);
                double rightMin = MinOfRange(y, p, right);
                double localMin = Math.Min(leftMin, rightMin);

                double score = y[p] - localMin;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPeak = p;
                }
            }

            return bestPeak;
        }

        /// <summary>
        /// 主谷评分：向左右扩展边界，取局部最大值，谷深（localMax-y[v]）最大者为主谷
        /// </summary>
        public static int? FindMainValley(double[] y, IList<int> valleys)
        {
            int n = y.Length;
            int? bestValley = null;
            double bestScore = double.NegativeInfinity;

            foreach (int v in valleys)
            {
                if (v < 0 || v >= n)
                {
                    continue;
                }

                // 向左找边界（左侧递减）
                int left = v;
                while (left > 0 && y[left - 1] > y[left])
                {
                    left--;
                }

                // 向右找边界（右侧递增）
                int right = v;
                while (right < n - 1 && y[right + 1] > y[right])
                {
                    right++;
                }

                // 左右局部最大值
                double leftMax = MaxOfRange(y, left, v);
                double rightMax = MaxOfRange(y, v, right);
                double localMax = Math.Max(leftMax, rightMax);

                double score = localMax - y[v];
                if (score > bestScore)
                {
                    bestScore = score;
                    bestValley = v;
                }
            }

            return bestValley;
        }

        #endregion

        #region 内部工具

        private static int IndexOfMax(double[] data)
        {
            int index = -1;
            double max = double.MinValue;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] > max)
                {
                    max = data[i];
                    index = i;
                }
            }

            return index;
        }

        private static int IndexOfMin(double[] data)
        {
            int index = -1;
            double min = double.MaxValue;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] < min)
                {
                    min = data[i];
                    index = i;
                }
            }

            return index;
        }

        private static double MinOfRange(double[] data, int start, int end)
        {
            double min = double.MaxValue;
            for (int i = start; i <= end; i++)
            {
                if (data[i] < min)
                {
                    min = data[i];
                }
            }

            return min;
        }

        private static double MaxOfRange(double[] data, int start, int end)
        {
            double max = double.MinValue;
            for (int i = start; i <= end; i++)
            {
                if (data[i] > max)
                {
                    max = data[i];
                }
            }

            return max;
        }

        #endregion

        #region 曲线显示颜色

        /// <summary>缺省曲线颜色（橙，输出曲线默认色）</summary>
        public const string DefaultCurveColor = "#E67E22";

        /// <summary>
        /// 规范化曲线颜色参数（编辑器按 WPF 语义预览）为图表控件可解析格式：
        /// 6 位 #RRGGBB 原样；8 位 #AARRGGBB 转换为 ScottPlot 约定的 #RRGGBBAA；非法值回退默认色。
        /// </summary>
        public static string NormalizeCurveColor(string? color)
        {
            string value = (color ?? string.Empty).Trim();
            if (value.StartsWith('#'))
            {
                value = value[1..];
            }

            foreach (char c in value)
            {
                if (!Uri.IsHexDigit(c))
                {
                    return DefaultCurveColor;
                }
            }

            return value.Length switch
            {
                6 => $"#{value}",
                8 => $"#{value[2..]}{value[..2]}",
                _ => DefaultCurveColor,
            };
        }

        #endregion

        #region 包络判定（曲线 OK/NG）

        /// <summary>包络方程的 Flee 编译缓存（表达式串 → 已编译上下文/委托）；编译一次、逐点设变量求值。</summary>
        private sealed class CachedEnvelopeExpression
        {
            public ExpressionContext Context { get; init; } = null!;
            public IDynamicExpression Expression { get; init; } = null!;
            public object Sync { get; } = new();
        }

        /// <summary>
        /// 包络表达式缓存的条目上限（阶段 4 D5）。键是用户可编辑的表达式串（键空间开放），
        /// 与阶段 2 B3 的口径一致：静态缓存必须有界。64 远大于实际同时存活的包络上下限表达式数，
        /// 淘汰只会让下一条表达式多编译一次，不影响判定结果。
        /// </summary>
        private const int MaxEnvelopeExpressionCacheEntries = 64;

        /// <summary>
        /// 包络方程缓存。改用 <see cref="BoundedLruCache{TKey,TValue}"/>（近似 LRU、有界）替代裸
        /// <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey,TValue}"/>：读无锁、满则淘汰最旧项。
        /// </summary>
        private static readonly BoundedLruCache<string, CachedEnvelopeExpression> EnvelopeExpressionCache =
            new(MaxEnvelopeExpressionCacheEntries, comparer: StringComparer.Ordinal);

        /// <summary>
        /// 曲线包络判定：对采集曲线每个点，其 Y 须落在 <c>[lower(x)-Tolerance, upper(x)+Tolerance]</c> 内。
        /// 默认非严格模式：首个超差点即短路返回 NG（记录其索引）；strict=true 才累计超差点数与最大偏差。
        /// 配置非法（点集/表达式缺失或求值异常）时 Error 非空且 IsOk=false。
        /// </summary>
        public static EnvelopeResult EvaluateEnvelope(CurveData curve, EnvelopeSpec spec, bool strict = false)
        {
            if (curve is null || curve.IsEmpty)
            {
                return new EnvelopeResult(false, "输入曲线为空，无法包络判定", -1, 0, 0);
            }

            if (spec is null || spec.Mode == EnvelopeMode.Off)
            {
                return new EnvelopeResult(true, null, -1, 0, 0);
            }

            double[] cx = curve.X;
            double[] cy = curve.Y;
            int n = cx.Length;

            return spec.Mode == EnvelopeMode.Points
                ? EvaluatePointsEnvelope(cx, cy, n, spec, strict)
                : EvaluateEquationEnvelope(cx, cy, n, spec, strict);
        }

        private static EnvelopeResult EvaluatePointsEnvelope(double[] cx, double[] cy, int n, EnvelopeSpec spec, bool strict)
        {
            PrepareSortedBound(spec.UpperPoints, out double[] ux, out double[] uy);
            PrepareSortedBound(spec.LowerPoints, out double[] lx, out double[] ly);
            if (ux.Length == 0 || lx.Length == 0)
            {
                return new EnvelopeResult(false, "点集包络缺少上限或下限点", -1, 0, 0);
            }

            int firstViolation = -1;
            int count = 0;
            double maxDev = 0;
            for (int i = 0; i < n; i++)
            {
                double x = cx[i];
                double upper = InterpolateBound(ux, uy, x, spec.Interpolation) + spec.Tolerance;
                double lower = InterpolateBound(lx, ly, x, spec.Interpolation) - spec.Tolerance;
                double dev = Deviation(cy[i], lower, upper);
                if (dev > 0)
                {
                    count++;
                    if (firstViolation < 0)
                    {
                        firstViolation = i;
                    }

                    if (dev > maxDev)
                    {
                        maxDev = dev;
                    }

                    if (!strict)
                    {
                        return new EnvelopeResult(false, null, i, 1, dev);
                    }
                }
            }

            return new EnvelopeResult(count == 0, null, firstViolation, count, maxDev);
        }

        private static EnvelopeResult EvaluateEquationEnvelope(double[] cx, double[] cy, int n, EnvelopeSpec spec, bool strict)
        {
            if (string.IsNullOrWhiteSpace(spec.UpperExpression) || string.IsNullOrWhiteSpace(spec.LowerExpression))
            {
                return new EnvelopeResult(false, "方程包络缺少上限或下限表达式", -1, 0, 0);
            }

            string variable = string.IsNullOrWhiteSpace(spec.VariableName) ? "x" : spec.VariableName;
            int firstViolation = -1;
            int count = 0;
            double maxDev = 0;
            for (int i = 0; i < n; i++)
            {
                double x = cx[i];
                double? up = EvaluateEnvelopeExpression(spec.UpperExpression!, variable, x, out string? errUpper);
                if (errUpper is not null)
                {
                    return new EnvelopeResult(false, $"上限表达式求值失败：{errUpper}", -1, 0, 0);
                }

                double? low = EvaluateEnvelopeExpression(spec.LowerExpression!, variable, x, out string? errLower);
                if (errLower is not null)
                {
                    return new EnvelopeResult(false, $"下限表达式求值失败：{errLower}", -1, 0, 0);
                }

                double dev = Deviation(cy[i], (low ?? 0) - spec.Tolerance, (up ?? 0) + spec.Tolerance);
                if (dev > 0)
                {
                    count++;
                    if (firstViolation < 0)
                    {
                        firstViolation = i;
                    }

                    if (dev > maxDev)
                    {
                        maxDev = dev;
                    }

                    if (!strict)
                    {
                        return new EnvelopeResult(false, null, i, 1, dev);
                    }
                }
            }

            return new EnvelopeResult(count == 0, null, firstViolation, count, maxDev);
        }

        /// <summary>点越界偏差：带内返回 0，否则返回超出边界的绝对量。</summary>
        private static double Deviation(double value, double lower, double upper)
        {
            if (value > upper)
            {
                return value - upper;
            }

            if (value < lower)
            {
                return lower - value;
            }

            return 0;
        }

        /// <summary>包络点集预处理：按 X 升序排序并对同 X 去重（保留最后一条）。</summary>
        private static void PrepareSortedBound((double X, double Y)[]? points, out double[] xs, out double[] ys)
        {
            xs = [];
            ys = [];
            if (points is null || points.Length == 0)
            {
                return;
            }

            List<double> kx = [];
            List<double> ky = [];
            foreach ((double x, double y) in points.OrderBy(p => p.X))
            {
                if (kx.Count > 0 && x == kx[^1])
                {
                    ky[^1] = y;
                }
                else
                {
                    kx.Add(x);
                    ky.Add(y);
                }
            }

            xs = [.. kx];
            ys = [.. ky];
        }

        /// <summary>在已排序的包络点集上求 x 处界值：区间外钳制到最近端点；区间内按插值方式取值。</summary>
        private static double InterpolateBound(double[] xs, double[] ys, double x, EnvelopeInterpolation mode)
        {
            if (x <= xs[0])
            {
                return ys[0];
            }

            int last = xs.Length - 1;
            if (x >= xs[last])
            {
                return ys[last];
            }

            int lo = 0;
            int hi = last;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (xs[mid] <= x)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            // xs[lo] <= x <= xs[hi]，hi == lo + 1
            if (mode == EnvelopeInterpolation.Step)
            {
                return ys[lo];
            }

            double span = xs[hi] - xs[lo];
            if (span <= 0)
            {
                return ys[lo];
            }

            double t = (x - xs[lo]) / span;
            return ys[lo] + t * (ys[hi] - ys[lo]);
        }

        /// <summary>
        /// 表达式缓存键 = 变量名 + 换行 + 表达式串。编译期声明哪个标识符由变量名决定，
        /// 同一表达式文本配不同变量名是两个不同的编译产物（若只按文本建键，误配变量名的配置会
        /// 命中“声明了另一个变量”的实例，求值时写成新变量、表达式却读那个从未被赋值的旧变量（永远拿 0），
        /// 造成包络判定静默出错）。分隔符用换行：变量名是标识符，不可能含换行，故无歧义。
        /// </summary>
        private static string BuildEnvelopeCacheKey(string variable, string expressionText) =>
            $"{variable}\n{expressionText}";

        private static double? EvaluateEnvelopeExpression(string expressionText, string variable, double x, out string? error)
        {
            error = null;
            CachedEnvelopeExpression cached;
            try
            {
                // BoundedLruCache 不提供 GetOrAdd（工厂语义由调用方实现，见该类设计注释）：
                // 未命中时现场编译再写回。并发下同一表达式最多被编译多次（后写者胜），
                // 各自持有独立实例且都能正常求值，故只影响命中率、不影响正确性。
                // 被淘汰的实例若仍被其他线程持有，其 Context/Expression 依旧可用（不做 Dispose）。
                string cacheKey = BuildEnvelopeCacheKey(variable, expressionText);
                if (!EnvelopeExpressionCache.TryGetValue(cacheKey, out cached!))
                {
                    ExpressionContext context = new();
                    context.Imports.AddType(typeof(ExpressionFunctionLibrary));
                    // 编译前先把自变量声明进 Context（置 0 占位）：Flee 的 dynamic 模式在 Build 期
                    // 就要解析标识符，否则报 “IdentifierElement: Could not find a field or property 'x'”
                    // 使整条方程包络永久判定失败（变量表在下面的 lock 里逐点写回，类型仍为 double）。
                    context.Variables[variable] = 0d;
                    IDynamicExpression expression = context.CompileDynamic(expressionText);
                    cached = new CachedEnvelopeExpression { Context = context, Expression = expression };
                    EnvelopeExpressionCache.Add(cacheKey, cached);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }

            lock (cached.Sync)
            {
                try
                {
                    cached.Context.Variables[variable] = x;
                    object? result = cached.Expression.Evaluate();
                    return Convert.ToDouble(result, CultureInfo.InvariantCulture);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return null;
                }
            }
        }

        /// <summary>包络绘制时对方程模式逐点采样的点数上限（超限等距抽稀）。</summary>
        private const int MaxEnvelopeSamplePoints = 2000;

        /// <summary>
        /// 按标样曲线生成上下限点集包络（StandardCurve 模式编辑期算法，结果写回点集参数后存盘）。
        /// 对每个检测范围段，取标样中落在段内的采样点，按 <paramref name="mode"/> 计算上/下限 Y：
        /// Offset → up=stdY+upperValue、low=stdY-lowerValue（绝对量）；
        /// Percent → up=stdY×(1+upperValue/100)、low=stdY×(1-lowerValue/100)。
        /// 各段结果按 X 升序拼接并对同 X 去重（复用点集包络口径）；完全落在标样 X 范围外的段自动跳过。
        /// Percent 模式遇标样含 0/负值时按语义照常计算（可能反转，交由上层提示）。
        /// 无任何有效点时返回 false 并给出 <paramref name="error"/>。
        /// </summary>
        public static bool TryBuildStandardEnvelope(
            CurveData standard,
            IReadOnlyList<RangeSegment> segments,
            EnvelopeLimitMode mode,
            double upperValue,
            double lowerValue,
            out (double X, double Y)[] upper,
            out (double X, double Y)[] lower,
            out string? error)
        {
            upper = [];
            lower = [];
            error = null;

            if (standard is null || standard.IsEmpty)
            {
                error = "标样曲线为空，无法生成包络";
                return false;
            }

            if (segments is null || segments.Count == 0)
            {
                error = "检测范围为空，无法生成包络";
                return false;
            }

            if (upperValue < 0 || lowerValue < 0)
            {
                error = "上/下限值不能为负";
                return false;
            }

            double[] sx = standard.X;
            double[] sy = standard.Y;
            List<(double X, double Y)> upperPts = [];
            List<(double X, double Y)> lowerPts = [];

            foreach (RangeSegment seg in segments)
            {
                for (int i = 0; i < sx.Length; i++)
                {
                    if (!seg.IsInRange(sx[i]))
                    {
                        continue;
                    }

                    double stdY = sy[i];
                    double up;
                    double low;
                    if (mode == EnvelopeLimitMode.Percent)
                    {
                        up = stdY * (1 + upperValue / 100.0);
                        low = stdY * (1 - lowerValue / 100.0);
                    }
                    else
                    {
                        up = stdY + upperValue;
                        low = stdY - lowerValue;
                    }

                    upperPts.Add((sx[i], up));
                    lowerPts.Add((sx[i], low));
                }
            }

            if (upperPts.Count == 0)
            {
                error = "检测范围内无标样曲线数据";
                return false;
            }

            PrepareSortedBound([.. upperPts], out double[] ux, out double[] uy);
            PrepareSortedBound([.. lowerPts], out double[] lx, out double[] ly);
            upper = new (double X, double Y)[ux.Length];
            lower = new (double X, double Y)[lx.Length];
            for (int i = 0; i < ux.Length; i++)
            {
                upper[i] = (ux[i], uy[i]);
            }

            for (int i = 0; i < lx.Length; i++)
            {
                lower[i] = (lx[i], ly[i]);
            }

            return true;
        }

        /// <summary>
        /// 把包络规格在给定 X 上采样为可绘制的上下折线点（供图表虚线显示与预览复用）。
        /// Points/StandardCurve 直接用点集自身 X；Equation 用 <paramref name="sampleXs"/> 逐点求值
        /// （超过 <see cref="MaxEnvelopeSamplePoints"/> 等距抽稀）。缺配置/求值失败时对应数组为空。
        /// </summary>
        public static void SampleEnvelopePoints(EnvelopeSpec spec, double[] sampleXs,
            out double[] ux, out double[] uy, out double[] lx, out double[] ly)
        {
            ux = []; uy = []; lx = []; ly = [];
            if (spec is null || spec.Mode == EnvelopeMode.Off)
            {
                return;
            }

            if (spec.Mode == EnvelopeMode.Equation)
            {
                if (string.IsNullOrWhiteSpace(spec.UpperExpression) && string.IsNullOrWhiteSpace(spec.LowerExpression))
                {
                    return;
                }

                string variable = string.IsNullOrWhiteSpace(spec.VariableName) ? "x" : spec.VariableName;
                double[] sampledXs = DecimateForSampling(sampleXs ?? [], MaxEnvelopeSamplePoints);
                List<double> upX = [];
                List<double> upY = [];
                List<double> lowX = [];
                List<double> lowY = [];
                foreach (double x in sampledXs)
                {
                    if (!string.IsNullOrWhiteSpace(spec.UpperExpression))
                    {
                        double? upVal = EvaluateEnvelopeExpression(spec.UpperExpression, variable, x, out string? errUp);
                        if (errUp is null && upVal.HasValue)
                        {
                            upX.Add(x);
                            upY.Add(upVal.Value);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(spec.LowerExpression))
                    {
                        double? lowVal = EvaluateEnvelopeExpression(spec.LowerExpression, variable, x, out string? errLow);
                        if (errLow is null && lowVal.HasValue)
                        {
                            lowX.Add(x);
                            lowY.Add(lowVal.Value);
                        }
                    }
                }

                ux = [.. upX]; uy = [.. upY]; lx = [.. lowX]; ly = [.. lowY];
                return;
            }

            // Points / StandardCurve：直接用点集 X
            PrepareSortedBound(spec.UpperPoints, out ux, out uy);
            PrepareSortedBound(spec.LowerPoints, out lx, out ly);
        }

        /// <summary>抽稀：点数超过上限时按索引等距取值（含首尾）。</summary>
        private static double[] DecimateForSampling(double[] xs, int maxPoints)
        {
            if (xs.Length <= maxPoints || maxPoints <= 1)
            {
                return xs;
            }

            double[] result = new double[maxPoints];
            for (int i = 0; i < maxPoints; i++)
            {
                int srcIndex = (int)((long)i * (xs.Length - 1) / (maxPoints - 1));
                result[i] = xs[srcIndex];
            }

            return result;
        }

        #endregion
    }
}
