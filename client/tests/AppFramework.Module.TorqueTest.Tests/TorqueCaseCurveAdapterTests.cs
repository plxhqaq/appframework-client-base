using AppFramework.Data.Processing.Models;
using AppFramework.Module.TorqueTest.Case;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 扭力模块的批量导出曲线适配器护栏（对应需求 5：「按位移分割成数据链输入，分割逻辑放模块里自定义」）。
///
/// 为什么值得单独测：切段与拼回必须互为逆运算 —— 拼错顺序会让导出的总曲线点序错乱，
/// 段数口径错会让"本来就跑不通的总曲线"静默通过。这里钉住三件事：
///   · 去程/回程两段切成后，键集合恰好是 Go/Back/Total（Total 必须一并给出，引用 Total 数据源的链条才跑得动）；
///   · TryMergeInputs 按 Go→Back 拼回，逐点等于原总曲线；
///   · 只增不返的总曲线必须失败，且错误文案里带期望段数（现场能从提示直接判断原因）。
/// </summary>
public sealed class TorqueCaseCurveAdapterTests
{
    private static TorqueCaseCurveAdapter Adapter => TorqueCaseCurveAdapter.Instance;

    [Fact]
    public void Split_ForwardThenReturn_YieldsGoBackAndTotal()
    {
        CurveData total = RoundTripCurve();

        bool ok = Adapter.TrySplitTotalCurve(total, out IReadOnlyDictionary<string, CurveData> inputs, out string? error);

        Assert.True(ok, error);
        Assert.Null(error);
        Assert.Equal(
            [TorqueCaseCurveAdapter.GoKey, TorqueCaseCurveAdapter.BackKey, TorqueCaseCurveAdapter.TotalKey],
            inputs.Keys);
        Assert.Equal(total.Count, inputs[TorqueCaseCurveAdapter.GoKey].Count + inputs[TorqueCaseCurveAdapter.BackKey].Count);
        Assert.Equal(total.X, inputs[TorqueCaseCurveAdapter.TotalKey].X);
        Assert.Equal(new double[] { 0, 1, 2, 3 }, inputs[TorqueCaseCurveAdapter.GoKey].X);
        Assert.Equal(new double[] { 2, 1, 0 }, inputs[TorqueCaseCurveAdapter.BackKey].X);
    }

    [Fact]
    public void Merge_GoThenBack_ReproducesTotalCurveExactly()
    {
        CurveData total = RoundTripCurve();
        Assert.True(Adapter.TrySplitTotalCurve(total, out IReadOnlyDictionary<string, CurveData> inputs, out _));

        bool ok = Adapter.TryMergeInputs(inputs, out CurveData? merged, out string? error);

        Assert.True(ok, error);
        Assert.NotNull(merged);
        Assert.Equal(total.X, merged!.X);
        Assert.Equal(total.Y, merged.Y);
    }

    [Fact]
    public void Split_MonotonicCurve_FailsAndReportsExpectedCount()
    {
        CurveData monotonic = new([0, 1, 2, 3], [0, 10, 20, 30]);

        bool ok = Adapter.TrySplitTotalCurve(monotonic, out IReadOnlyDictionary<string, CurveData> inputs, out string? error);

        Assert.False(ok);
        Assert.Empty(inputs);
        Assert.NotNull(error);
        Assert.Contains(TorqueCaseCurveAdapter.ExpectedSegmentCount.ToString(), error, StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_WithMissingSegment_FailsAndNamesTheKey()
    {
        Dictionary<string, CurveData> inputs = new(StringComparer.Ordinal)
        {
            [TorqueCaseCurveAdapter.GoKey] = new CurveData([0, 1], [0, 10]),
        };

        Assert.False(Adapter.TryMergeInputs(inputs, out CurveData? merged, out string? error));
        Assert.Null(merged);
        Assert.Contains(TorqueCaseCurveAdapter.BackKey, error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Locators_PointAtLayoutSpecificTotalCurve()
    {
        // 老结构：详细数据\运行轮次_*.csv（另有一次不限目录的兜底）；
        // 新结构：@Curve（曲线数据）\Total.csv（同样有兜底）
        IReadOnlyList<CaseTotalCurveLocator> legacy = Adapter.GetTotalCurveLocators(CaseStorageLayout.Legacy);
        Assert.Equal(TorqueCaseCurveAdapter.LegacyFolderName, legacy[0].RelativeDirectory);
        Assert.Equal("运行轮次_*.csv", legacy[0].FileNamePattern);
        Assert.Null(legacy[1].RelativeDirectory);

        IReadOnlyList<CaseTotalCurveLocator> current = Adapter.GetTotalCurveLocators(CaseStorageLayout.Current);
        Assert.Equal("@Curve", current[0].RelativeDirectory);
        Assert.Equal("Total.csv", current[0].FileNamePattern);
        Assert.Null(current[1].RelativeDirectory);
    }

    [Fact]
    public void LegacySchema_UsesLegacyProgramColumnHeaders()
    {
        CaseCurveFileSchema schema = Adapter.GetLegacyCurveFileSchema();

        Assert.Equal("详细数据", schema.FolderName);
        Assert.Equal("运行轮次_{0}.csv", schema.FileNameFormat);
        Assert.Equal("时间（ms）", schema.TimeColumnHeader);
        Assert.Equal("角度（°）", schema.XColumnHeader);
        Assert.Equal("扭矩（N.mm）", schema.YColumnHeader);
        // 原始数据另存一份（老程序 5 类产物之一），且文件名必须能被 locator 排除（更长，取最短名时不会误命中）
        Assert.Equal("运行轮次_{0}_原始数据.csv", schema.RawFileNameFormat);
    }

    [Fact]
    public void SegmentSourceKeys_MatchMergeOrder()
    {
        Assert.Equal(["Go", "Back"], Adapter.SegmentSourceKeys);
        Assert.Equal("Total", Adapter.TotalSourceKey);
    }

    /// <summary>去程 4 点 + 回程 3 点（X 先增后减）→ 恰好 2 段</summary>
    private static CurveData RoundTripCurve() => new(
        [0, 1, 2, 3, 2, 1, 0],
        [0, 10, 20, 30, 25, 15, 5]);
}
