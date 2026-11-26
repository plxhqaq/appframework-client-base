using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Client.Tests.Math;

/// <summary>
/// <see cref="CurveSegmenter"/> 的切段/切片/拼接口径护栏（批量导出的数学底座）。
///
/// 为什么值得测：扭力「去程/回程」与虚位「去程/回程/二次去程」都只是
/// <see cref="CurveSegmenter.SplitByXDirectionChange"/> 的调用方，切段一旦多切/少切/丢点，
/// 模块只能报「段数不符」——真正的错因会藏在这一层。这里逐条钉住：
///   · 方向翻转处才切（新段首点 = 翻转点，两段共用该点）；
///   · 持平（<c>|dx| &lt;= span*1e-6</c>）不改变方向，避免平台段被高频抖动切碎；
///   · 碎片合并后仍满足「有序不重叠且 ΣCount == 总点数」；
///   · <see cref="CurveSegmenter.Slice"/> 与 <see cref="CurveSegmenter.Concat"/> 往返一致。
///
/// 纯内存、无 IO、无硬件、无 UI。
/// </summary>
public sealed class CurveSegmenterTests
{
    [Fact]
    public void Split_MonotonicIncreasing_ReturnsSingleSegmentCoveringAllPoints()
    {
        CurveData curve = MakeCurve([0, 1, 2, 3, 4], [0, 10, 20, 30, 40]);

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve);

        CurveSegment only = Assert.Single(segments);
        Assert.Equal(0, only.Start);
        Assert.Equal(5, only.Count);
    }

    [Fact]
    public void Split_IncreaseThenDecrease_ReturnsTwoContiguousSegments()
    {
        // X: 0 1 2 3 3 2 1 0 —— 平台段（idx=3→4）不改变方向，首次观测到递减在 idx=5，切在该点
        CurveData curve = MakeCurve([0, 1, 2, 3, 3, 2, 1, 0], [0, 1, 2, 3, 4, 5, 6, 7]);

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve);

        Assert.Equal(2, segments.Count);
        Assert.Equal(new CurveSegment(0, 5), segments[0]);
        Assert.Equal(new CurveSegment(5, 3), segments[1]);
        // 有序、不重叠、无丢点：后段起点 = 前段起点 + 前段点数
        Assert.Equal(segments[0].Start + segments[0].Count, segments[1].Start);
        Assert.Equal(curve.Count, segments.Sum(segment => segment.Count));
        Assert.Equal(curve.Count, segments[^1].Start + segments[^1].Count);
    }

    [Fact]
    public void Split_IncreaseDecreaseIncrease_ReturnsThreeSegments()
    {
        CurveData curve = MakeCurve([0, 1, 2, 3, 2, 1, 2, 3], [0, 1, 2, 3, 4, 5, 6, 7]);

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve);

        Assert.Equal(3, segments.Count);
        Assert.Equal(0, segments[0].Start);
        Assert.Equal(4, segments[1].Start);
        Assert.Equal(6, segments[2].Start);
        Assert.Equal(curve.Count, segments.Sum(segment => segment.Count));
        Assert.Equal(curve.Count, segments[^1].Start + segments[^1].Count);
    }

    [Fact]
    public void Split_FlatStretchAndSubEpsilonJitter_DoNotStartNewSegment()
    {
        // 平台段 + 远小于 span*1e-6 的回退（span=20 → eps=2e-5）：一律视为持平，不切段
        double[] x = [0, 2, 4, 4, 4, 6 - 1e-9, 8, 10, 12, 14, 16, 18, 20];
        CurveData curve = MakeCurve(x, Enumerable.Range(0, x.Length).Select(i => (double)i).ToArray());

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve);

        CurveSegment only = Assert.Single(segments);
        Assert.Equal(x.Length, only.Count);
    }

    [Fact]
    public void Split_ShortTailFragment_IsMergedIntoPreviousSegment()
    {
        // 60 点去程 + 2 点回程：minCount = ceil(0.05 * 62) = 4 → 2 点碎片并入前段
        List<double> xs = [];
        List<double> ys = [];
        for (int i = 0; i < 60; i++)
        {
            xs.Add(i);
            ys.Add(i);
        }

        xs.Add(58);
        ys.Add(100);
        xs.Add(56);
        ys.Add(101);
        CurveData curve = new([.. xs], [.. ys]);

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve);

        CurveSegment only = Assert.Single(segments);
        Assert.Equal(curve.Count, only.Count);
    }

    [Fact]
    public void Split_ShortHeadFragment_IsMergedIntoNextSegment()
    {
        // 2 点去程 + 60 点回程：首段碎片并入次段
        List<double> xs = [0, 1];
        List<double> ys = [0, 1];
        for (int i = 0; i < 60; i++)
        {
            xs.Add(1 - i);
            ys.Add(i + 2);
        }

        CurveData curve = new([.. xs], [.. ys]);

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve);

        CurveSegment only = Assert.Single(segments);
        Assert.Equal(0, only.Start);
        Assert.Equal(curve.Count, only.Count);
    }

    [Fact]
    public void Split_ZeroMinSpanRatio_KeepsFragments()
    {
        // 关闭碎片合并：同一份数据应保留 2 段（护栏：合并开关真的只由参数控制）
        // 40 点去程 + 1 点回程 → minCount = ceil(0.05 * 41) = 3，尾段 1 点 < 3 会被并入前段
        List<double> xs = [.. Enumerable.Range(0, 40).Select(i => (double)i)];
        xs.Add(38);
        CurveData curve = MakeCurve([.. xs], [.. Enumerable.Range(0, 41).Select(i => (double)i)]);

        IReadOnlyList<CurveSegment> merged = CurveSegmenter.SplitByXDirectionChange(curve);
        IReadOnlyList<CurveSegment> unmerged = CurveSegmenter.SplitByXDirectionChange(curve, minSpanRatio: 0);

        Assert.Single(merged);
        Assert.Equal(2, unmerged.Count);
        Assert.Equal(new CurveSegment(40, 1), unmerged[1]);
    }

    [Fact]
    public void Split_EmptyOrSinglePoint_ReturnsEmptyList()
    {
        Assert.Empty(CurveSegmenter.SplitByXDirectionChange(MakeCurve([], [])));
        Assert.Empty(CurveSegmenter.SplitByXDirectionChange(MakeCurve([1], [2])));
    }

    [Fact]
    public void Split_ZeroXSpan_TreatsWholeCurveAsSingleSegment()
    {
        // X 全部相同：无方向可言，整条按单段返回（由模块报「段数不符」，不在这里猜）
        CurveData curve = MakeCurve([5, 5, 5, 5], [1, 2, 3, 4]);

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve);

        CurveSegment only = Assert.Single(segments);
        Assert.Equal(curve.Count, only.Count);
    }

    [Fact]
    public void Split_NullCurve_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CurveSegmenter.SplitByXDirectionChange(null!));
    }

    [Fact]
    public void Slice_ThenConcat_RestoresOriginalCurve()
    {
        CurveData curve = MakeCurve([0, 1, 2, 3, 2, 1, 0], [10, 11, 12, 13, 14, 15, 16]);

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(curve, minSpanRatio: 0);
        List<CurveData> parts = [.. segments.Select(segment => CurveSegmenter.Slice(curve, segment.Start, segment.Count))];
        CurveData merged = CurveSegmenter.Concat(parts);

        // 段是原曲线的连续划分（不重叠、不丢点）：按顺序拼回即逐点还原
        Assert.Equal(2, parts.Count);
        Assert.Equal(curve.X, merged.X);
        Assert.Equal(curve.Y, merged.Y);
        Assert.Equal(13d, parts[0].Y[^1]); // 去程末点
        Assert.Equal(14d, parts[1].Y[0]);  // 回程首点
    }

    [Fact]
    public void Slice_CopiesData_DoesNotShareSourceArrays()
    {
        CurveData curve = MakeCurve([0, 1, 2], [10, 20, 30]);

        CurveData slice = CurveSegmenter.Slice(curve, 0, 3);

        Assert.Equal(curve.X, slice.X);
        Assert.NotSame(curve.X, slice.X);
        Assert.NotSame(curve.Y, slice.Y);
    }

    [Fact]
    public void Slice_OutOfRange_Throws()
    {
        CurveData curve = MakeCurve([0, 1, 2], [10, 20, 30]);

        Assert.Throws<ArgumentOutOfRangeException>(() => CurveSegmenter.Slice(curve, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => CurveSegmenter.Slice(curve, -1, 1));
    }

    [Fact]
    public void Concat_PreservesPartOrderAndSkipsNulls()
    {
        CurveData merged = CurveSegmenter.Concat(
        [
            MakeCurve([0, 1], [10, 11]),
            null!,
            MakeCurve([2], [12]),
        ]);

        Assert.Equal([0d, 1d, 2d], merged.X);
        Assert.Equal([10d, 11d, 12d], merged.Y);
    }

    [Fact]
    public void Slice_ThenConcat_KeepsAcquisitionTimeAxis()
    {
        // 老程序存盘曲线的时间轴不等间隔（206/208/210/214）：切段与拼回都不能把它丢掉或重编号
        CurveData curve = new([0, 1, 2, 3], [10, 11, 12, 13], [206, 208, 210, 214]);

        CurveData head = CurveSegmenter.Slice(curve, 0, 2);
        CurveData tail = CurveSegmenter.Slice(curve, 2, 2);
        CurveData merged = CurveSegmenter.Concat([head, tail]);

        Assert.NotNull(head.Time);
        Assert.Equal([206d, 208d], head.Time!);
        Assert.NotNull(merged.Time);
        Assert.Equal([206d, 208d, 210d, 214d], merged.Time!);
    }

    [Fact]
    public void Concat_AnyPartWithoutTime_DropsTimeAxis()
    {
        // 只要有一段没有时间轴，拼出来的时间无法自洽：宁可没有，不编造
        CurveData withTime = new([0, 1], [10, 11], [100, 120]);
        CurveData withoutTime = new([2], [12]);

        CurveData merged = CurveSegmenter.Concat([withTime, withoutTime]);

        Assert.Null(merged.Time);
    }

    [Fact]
    public void Concat_AllPartsEmpty_ReturnsEmptyCurve()
    {
        CurveData merged = CurveSegmenter.Concat([MakeCurve([], [])]);

        Assert.True(merged.IsEmpty);
    }

    private static CurveData MakeCurve(double[] x, double[] y) => new(x, y);
}
