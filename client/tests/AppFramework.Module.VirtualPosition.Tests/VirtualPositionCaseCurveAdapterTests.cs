using AppFramework.Data.Processing.Models;
using AppFramework.Module.VirtualPosition.Case;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 虚位模块的批量导出曲线适配器护栏（对应需求 5：「虚位 3 段、分割逻辑放模块里自定义」）。
///
/// 与扭力的差异只有「段数 3」和「段名 Go/Back/Go2」，其余语义必须一致；这里除了切段/拼回，
/// 额外钉住老程序容易搞错的一点：<b>拼回顺序（Go→Back→Go2）≠ 图表绘制顺序（Go→Go2→Back）</b>。
/// 若把两者统一，要么图例/颜色错位，要么还原出的总曲线点序错乱 —— 所以顺序在这里显式断言。
/// </summary>
public sealed class VirtualPositionCaseCurveAdapterTests
{
    private static VirtualPositionCaseCurveAdapter Adapter => VirtualPositionCaseCurveAdapter.Instance;

    [Fact]
    public void Split_ThreePhases_YieldsGoBackGo2AndTotal()
    {
        CurveData total = ThreePhaseCurve();

        bool ok = Adapter.TrySplitTotalCurve(total, out IReadOnlyDictionary<string, CurveData> inputs, out string? error);

        Assert.True(ok, error);
        Assert.Null(error);
        Assert.Equal(
            [VirtualPositionCaseCurveAdapter.GoKey, VirtualPositionCaseCurveAdapter.BackKey, VirtualPositionCaseCurveAdapter.Go2Key,
             VirtualPositionCaseCurveAdapter.TotalKey],
            inputs.Keys);
        Assert.Equal(total.Count, inputs[VirtualPositionCaseCurveAdapter.TotalKey].Count);
        Assert.Equal(
            total.Count,
            inputs[VirtualPositionCaseCurveAdapter.GoKey].Count
            + inputs[VirtualPositionCaseCurveAdapter.BackKey].Count
            + inputs[VirtualPositionCaseCurveAdapter.Go2Key].Count);
    }

    [Fact]
    public void Split_PhaseBoundaries_FollowXDirectionChanges()
    {
        CurveData total = ThreePhaseCurve();

        Assert.True(Adapter.TrySplitTotalCurve(total, out IReadOnlyDictionary<string, CurveData> inputs, out _));

        // 去程 X 递增 → 回程 X 递减 → 二次去程 X 再递增
        Assert.Equal(new double[] { 0, 1, 2 }, inputs[VirtualPositionCaseCurveAdapter.GoKey].X);
        Assert.Equal(new double[] { 1, 0 }, inputs[VirtualPositionCaseCurveAdapter.BackKey].X);
        Assert.Equal(new double[] { 1, 2 }, inputs[VirtualPositionCaseCurveAdapter.Go2Key].X);
    }

    [Fact]
    public void MergeGoBackGo2_ReproducesTotalCurveExactly()
    {
        CurveData total = ThreePhaseCurve();
        Assert.True(Adapter.TrySplitTotalCurve(total, out IReadOnlyDictionary<string, CurveData> inputs, out _));

        bool ok = Adapter.TryMergeInputs(inputs, out CurveData? merged, out string? error);

        Assert.True(ok, error);
        Assert.NotNull(merged);
        Assert.Equal(total.X, merged!.X);
        Assert.Equal(total.Y, merged.Y);
    }

    [Fact]
    public void Split_TwoPhaseCurve_FailsAndReportsExpectedCount()
    {
        // 只有去程 + 回程（扭力的形状）不能满足虚位的 3 段要求
        CurveData twoPhase = new([0, 1, 2, 1, 0], [0, 10, 20, 10, 0]);

        bool ok = Adapter.TrySplitTotalCurve(twoPhase, out IReadOnlyDictionary<string, CurveData> inputs, out string? error);

        Assert.False(ok);
        Assert.Empty(inputs);
        Assert.NotNull(error);
        Assert.Contains(VirtualPositionCaseCurveAdapter.ExpectedSegmentCount.ToString(), error, StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_WithMissingSegment_FailsAndNamesTheKey()
    {
        Dictionary<string, CurveData> inputs = new(StringComparer.Ordinal)
        {
            [VirtualPositionCaseCurveAdapter.GoKey] = new CurveData([0, 1], [0, 10]),
            [VirtualPositionCaseCurveAdapter.BackKey] = new CurveData([1, 0], [10, 0]),
        };

        Assert.False(Adapter.TryMergeInputs(inputs, out CurveData? merged, out string? error));
        Assert.Null(merged);
        Assert.Contains(VirtualPositionCaseCurveAdapter.Go2Key, error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Locators_PointAtLayoutSpecificTotalCurve()
    {
        IReadOnlyList<CaseTotalCurveLocator> legacy = Adapter.GetTotalCurveLocators(CaseStorageLayout.Legacy);
        Assert.Equal(VirtualPositionCaseCurveAdapter.LegacyFolderName, legacy[0].RelativeDirectory);
        Assert.Equal("运行轮次_*.csv", legacy[0].FileNamePattern);

        IReadOnlyList<CaseTotalCurveLocator> current = Adapter.GetTotalCurveLocators(CaseStorageLayout.Current);
        Assert.Equal("@Curve", current[0].RelativeDirectory);
        Assert.Equal("Total.csv", current[0].FileNamePattern);
        Assert.Null(current[1].RelativeDirectory);
    }

    [Fact]
    public void LegacySchema_MatchesLegacyProgramColumnHeaders()
    {
        CaseCurveFileSchema schema = Adapter.GetLegacyCurveFileSchema();

        Assert.Equal("详细数据", schema.FolderName);
        Assert.Equal("运行轮次_{0}.csv", schema.FileNameFormat);
        // 虚位历史文件同样用这三列（老程序复用同一套明细写入代码）
        Assert.Equal("时间（ms）", schema.TimeColumnHeader);
        Assert.Equal("角度（°）", schema.XColumnHeader);
        Assert.Equal("扭矩（N.mm）", schema.YColumnHeader);
        Assert.Equal("运行轮次_{0}_原始数据.csv", schema.RawFileNameFormat);
    }

    [Fact]
    public void SegmentSourceKeys_AreMergeOrderNotChartOrder()
    {
        // 拼回顺序 = 采集相位顺序；图表绘制顺序（Go/Go2/Back）在 ChartSpec 里单独声明
        Assert.Equal(["Go", "Back", "Go2"], Adapter.SegmentSourceKeys);
        Assert.Equal("Total", Adapter.TotalSourceKey);
    }

    /// <summary>去程 3 点 + 回程 2 点 + 二次去程 2 点（X: 增 → 减 → 增）</summary>
    private static CurveData ThreePhaseCurve() => new(
        [0, 1, 2, 1, 0, 1, 2],
        [0, 10, 20, 10, 0, 10, 20]);
}
