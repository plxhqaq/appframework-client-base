using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Shared;

/// <summary>
/// 曲线段（起点下标 + 点数），用于描述一条总曲线被切成的若干段。
/// </summary>
/// <param name="Start">段首点在原曲线中的下标（含）</param>
/// <param name="Count">段内点数</param>
public readonly record struct CurveSegment(int Start, int Count);

/// <summary>
/// 曲线切段/拼接纯函数（无工具上下文、无状态，可单测）。
/// <para>
/// 职责边界：只做"按 X 方向反转切段"这一件事的通用数学；
/// "切出几段、每段叫什么"属模块语义（如扭力去程/回程、虚位三段），由模块适配器决定。
/// </para>
/// </summary>
public static class CurveSegmenter
{
    /// <summary>
    /// 按 X 方向反转切段：X 递增段与递减段各成一段，方向每次翻转即切一次。
    /// <para>
    /// 口径：以全曲线 X 跨度 <c>span</c> 为尺度，<c>eps = span * 1e-6</c>；
    /// <c>|dx| &lt;= eps</c> 视为持平且不改变当前方向（避免平台段被高频抖动切成碎片）；
    /// 方向翻转处切在翻转点（新段首点 = 该点，两段共用该边界点）。
    /// </para>
    /// <para>
    /// 切完后把点数少于 <c>ceil(minSpanRatio * 总点数)</c> 的碎片并入相邻段（后段并入前段，首段并入次段）；
    /// 传 <paramref name="minSpanRatio"/> = 0 可关闭碎片合并。
    /// 返回的段有序、不重叠，且 <c>Σ Count == curve.Count</c>；无方向翻转时返回单段。
    /// </para>
    /// </summary>
    /// <param name="curve">总曲线</param>
    /// <param name="minSpanRatio">碎片阈值占全曲线点数的比例（默认 5%）</param>
    /// <returns>切分结果；曲线为空或只有一个点时返回空列表</returns>
    public static IReadOnlyList<CurveSegment> SplitByXDirectionChange(CurveData curve, double minSpanRatio = 0.05)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (curve.Count < 2)
        {
            return [];
        }

        double minX = double.MaxValue;
        double maxX = double.MinValue;
        for (int i = 0; i < curve.Count; i++)
        {
            double x = curve.X[i];
            if (x < minX)
            {
                minX = x;
            }

            if (x > maxX)
            {
                maxX = x;
            }
        }

        double eps = (maxX - minX) * 1e-6;
        if (!(eps > 0))
        {
            // 跨度为 0（全部同一点）：无方向可言，整条视为单段
            return [new CurveSegment(0, curve.Count)];
        }

        List<int> starts = [0];
        int direction = 0;
        for (int i = 1; i < curve.Count; i++)
        {
            double dx = curve.X[i] - curve.X[i - 1];
            if (Math.Abs(dx) <= eps)
            {
                continue;
            }

            int sign = dx > 0 ? 1 : -1;
            if (direction == 0)
            {
                direction = sign;
                continue;
            }

            if (sign != direction)
            {
                starts.Add(i);
                direction = sign;
            }
        }

        List<CurveSegment> segments = new(starts.Count);
        for (int i = 0; i < starts.Count; i++)
        {
            int start = starts[i];
            int end = i + 1 < starts.Count ? starts[i + 1] : curve.Count;
            segments.Add(new CurveSegment(start, end - start));
        }

        int minCount = (int)Math.Ceiling(minSpanRatio * curve.Count);
        return minCount > 1 && segments.Count > 1 ? MergeFragments(segments, minCount) : segments;
    }

    /// <summary>
    /// 取曲线的一段（复制为新数组，不共享原数组引用）。
    /// </summary>
    /// <param name="curve">源曲线</param>
    /// <param name="start">起始下标（含）</param>
    /// <param name="count">点数</param>
    /// <returns>切出的新曲线</returns>
    /// <exception cref="ArgumentOutOfRangeException">区间越界</exception>
    public static CurveData Slice(CurveData curve, int start, int count)
    {
        ArgumentNullException.ThrowIfNull(curve);
        if (start < 0 || count < 0 || start + count > curve.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(start), $"切段区间越界：start={start}, count={count}, total={curve.Count}");
        }

        double[] x = new double[count];
        double[] y = new double[count];
        Array.Copy(curve.X, start, x, 0, count);
        Array.Copy(curve.Y, start, y, 0, count);

        // 时间轴跟随切段（老程序曲线带真实采集时间，丢掉就只能编造等间隔）
        double[]? time = null;
        if (curve.Time is { } sourceTime)
        {
            time = new double[count];
            Array.Copy(sourceTime, start, time, 0, count);
        }

        return new CurveData(x, y, time);
    }

    /// <summary>
    /// 按给定顺序拼接多条曲线（预分配 + Array.Copy，不做 LINQ）。
    /// </summary>
    /// <param name="parts">按拼接顺序排列的曲线（null 项忽略）</param>
    /// <returns>拼接结果；无可拼接内容时返回空曲线</returns>
    public static CurveData Concat(IReadOnlyList<CurveData> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        int total = 0;
        foreach (CurveData? part in parts)
        {
            if (part is not null)
            {
                total += part.Count;
            }
        }

        double[] x = new double[total];
        double[] y = new double[total];

        // 时间轴只在「所有参与拼接的段都带时间」时才保留：混合来源的时间轴没有意义
        bool keepTime = true;
        foreach (CurveData? part in parts)
        {
            if (part is not null && !part.IsEmpty && part.Time is null)
            {
                keepTime = false;
                break;
            }
        }

        double[]? time = keepTime && total > 0 ? new double[total] : null;
        int offset = 0;
        foreach (CurveData? part in parts)
        {
            if (part is null || part.IsEmpty)
            {
                continue;
            }

            Array.Copy(part.X, 0, x, offset, part.Count);
            Array.Copy(part.Y, 0, y, offset, part.Count);
            if (time is not null)
            {
                Array.Copy(part.Time!, 0, time, offset, part.Count);
            }

            offset += part.Count;
        }

        return new CurveData(x, y, time);
    }

    /// <summary>
    /// 碎片合并：每个点数不足阈值的段并入前一段；若只剩首段不足阈值，则并入次段。
    /// </summary>
    private static List<CurveSegment> MergeFragments(List<CurveSegment> segments, int minCount)
    {
        List<CurveSegment> merged = new(segments.Count);
        foreach (CurveSegment segment in segments)
        {
            if (merged.Count > 0 && segment.Count < minCount)
            {
                CurveSegment previous = merged[^1];
                merged[^1] = new CurveSegment(previous.Start, previous.Count + segment.Count);
            }
            else
            {
                merged.Add(segment);
            }
        }

        while (merged.Count > 1 && merged[0].Count < minCount)
        {
            merged[1] = new CurveSegment(merged[0].Start, merged[0].Count + merged[1].Count);
            merged.RemoveAt(0);
        }

        return merged;
    }
}
