using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Client.Tests.Math;

/// <summary>
/// 曲线数学算法库 <see cref="CurveMath"/>（public static，纯函数）。
///
/// 为什么值得测：这些方法是曲线处理链（区间极值 / 梯度 / Otsu / 拐点分离）的数值内核，
/// 结果直接进判定与图线；公式或边界条件（>=/<= 的「取最后一个」tie-break、空数组、dx≈0 退化）
/// 一旦漂移，单靠肉眼看不出。此处对每个纯函数锁定其确定性行为与边界（G1-3 余下项）。
///
/// 全部用例仅传入内存数组，无 UI / 硬件 / 数据库 / 资源解析依赖。
/// </summary>
public sealed class CurveMathTests
{
    [Theory]
    [InlineData(5.0, 1.0, 5.0, true)]   // 上界闭
    [InlineData(1.0, 1.0, 5.0, true)]   // 下界闭
    [InlineData(3.0, 1.0, 5.0, true)]
    [InlineData(0.5, 1.0, 5.0, false)]
    [InlineData(5.5, 1.0, 5.0, false)]
    public void IsInClosedRange_IsInclusive(double value, double min, double max, bool expected)
    {
        Assert.Equal(expected, CurveMath.IsInClosedRange(value, min, max));
    }

    [Fact]
    public void GetIndicesInXYRanges_SelectsBothAxisBounds()
    {
        double[] x = [0, 1, 2, 3, 4];
        double[] y = [0, 10, 20, 30, 40];

        int[] indices = CurveMath.GetIndicesInXYRanges(x, y, xStart: 1, xEnd: 3, yStart: 10, yEnd: 30);

        int[] expected = [1, 2, 3];
        Assert.Equal(expected, indices);
    }

    [Fact]
    public void GetIndicesInXYRanges_ThrowsOnLengthMismatch()
    {
        Assert.Throws<ArgumentException>(() =>
            CurveMath.GetIndicesInXYRanges([0, 1], [0], xStart: 0, xEnd: 1, yStart: 0, yEnd: 1));
    }

    [Fact]
    public void SectionMaxYByX_ReturnsLastMaximum_TieBreak()
    {
        // y 序列有两个 9，>= 比较保证取最后一个（与旧程序一致）
        double[] x = [0, 1, 2, 3];
        double[] y = [5, 9, 9, 3];

        (double Y, double X)? result = CurveMath.SectionMaxYByX(x, y, _ => true);

        Assert.NotNull(result);
        Assert.Equal(9.0, result.Value.Y);
        Assert.Equal(2.0, result.Value.X); // 后一个 9 的 x
    }

    [Fact]
    public void SectionMaxYByX_ReturnsNull_WhenNoPointMatches()
    {
        Assert.Null(CurveMath.SectionMaxYByX([0, 1], [5, 9], _ => false));
    }

    [Fact]
    public void SectionMinYByX_ReturnsLastMinimum_TieBreak()
    {
        double[] x = [0, 1, 2];
        double[] y = [3, 1, 1];

        (double Y, double X)? result = CurveMath.SectionMinYByX(x, y, _ => true);

        Assert.NotNull(result);
        Assert.Equal(1.0, result.Value.Y);
        Assert.Equal(2.0, result.Value.X); // <= 比较取最后一个最小值
    }

    [Fact]
    public void SectionAverageYByX_MeanOfMatched_AndNullWhenEmpty()
    {
        double[] x = [0, 1, 2, 3];
        double[] y = [10, 20, 30, 40];

        double? avg = CurveMath.SectionAverageYByX(x, y, v => v <= 1); // 命中 x=0,1 → (10+20)/2

        Assert.Equal(15.0, avg);
        Assert.Null(CurveMath.SectionAverageYByX(x, y, _ => false));
    }

    [Fact]
    public void NearestYByX_PicksSmallestDistance_AndNullOnEmpty()
    {
        double[] x = [0, 10, 20];
        double[] y = [1, 2, 3];

        (double X, double Y)? result = CurveMath.NearestYByX(x, y, targetX: 11); // 距 11 最近是 x=10

        Assert.NotNull(result);
        Assert.Equal(10.0, result.Value.X);
        Assert.Equal(2.0, result.Value.Y);
        Assert.Null(CurveMath.NearestYByX([], [], 0));
    }

    [Fact]
    public void FindLastMaxPosition_ReturnsLastOccurrence()
    {
        Assert.Equal(3, CurveMath.FindLastMaxPosition([1, 5, 3, 5, 2])); // 最大值 5 的最后一次出现
        Assert.Equal(2, CurveMath.FindLastMaxPosition([4, 4, 4]));       // 全相等取末尾
        Assert.Equal(-1, CurveMath.FindLastMaxPosition([]));             // 空数组哨兵
    }

    [Fact]
    public void SafeGradient_LinearData_IsConstantSlope()
    {
        double[] x = [0, 1, 2, 3];
        double[] y = [0, 2, 4, 6]; // y = 2x

        double[] grad = CurveMath.SafeGradient(y, x);

        Assert.Equal(4, grad.Length);
        Assert.Equal(2.0, grad[0], 10);
        Assert.Equal(2.0, grad[1], 10);
        Assert.Equal(2.0, grad[2], 10);
        Assert.Equal(2.0, grad[3], 10);
    }

    [Fact]
    public void SafeGradient_DegenerateX_ProducesNaNAtInterior()
    {
        double[] x = [5, 5, 5]; // dx 恒为 0
        double[] y = [1, 2, 3];

        double[] grad = CurveMath.SafeGradient(y, x);

        Assert.True(double.IsNaN(grad[1])); // 中间点 dx≈0 → NaN
    }

    [Fact]
    public void OtsuThreshold_EdgeCases_AndStaysWithinDataRange()
    {
        Assert.Equal(0.0, CurveMath.OtsuThreshold([]));                 // 空 → 0
        Assert.Equal(7.0, CurveMath.OtsuThreshold([7, 7, 7]));          // 全相等 → min

        // 双峰数据：阈值必落在数据 [min,max] 之内（防归一化比例漂移越界）
        double threshold = CurveMath.OtsuThreshold([0, 0, 0, 0, 100, 100, 100, 100]);
        Assert.InRange(threshold, 0.0, 100.0);
    }

    [Fact]
    public void OtsuThresholdLegacy_EdgeCases_MatchLegacyContract()
    {
        // 老程序 SeparateByOtsu 的边界契约：空 → 0；全相等 → min
        Assert.Equal(0.0, CurveMath.OtsuThresholdLegacy([]));
        Assert.Equal(7.0, CurveMath.OtsuThresholdLegacy([7, 7, 7]));

        // 双峰数据：阈值必落在 [min,max] 内（byte 量化 + 高斯平滑 + 反归一化不能越界）
        double threshold = CurveMath.OtsuThresholdLegacy([0, 0, 0, 0, 100, 100, 100, 100]);
        Assert.InRange(threshold, 0.0, 100.0);
    }

    [Fact]
    public void SeparateByThreshold_SplitsByTolerance()
    {
        double[] arr = [1, 5, 7, 10];
        List<int> big = [];
        List<int> small = [];

        // threshold + tolerance = 7，严格大于才归大端 → 仅 10
        CurveMath.SeparateByThreshold(arr, threshold: 5, tolerance: 2, big, small);

        int[] expectedBig = [3];
        int[] expectedSmall = [0, 1, 2];
        Assert.Equal(expectedBig, big);
        Assert.Equal(expectedSmall, small);
    }

    // --- 以下为 ByX 系列已测函数的 X↔Y 镜像补齐（锁定同样的 tie-break / 边界，G1-3 余下项）---

    [Fact]
    public void SectionMaxXByY_ReturnsLastMaximum_TieBreak()
    {
        // x 序列有两个 9，>= 比较保证取最后一个
        double[] x = [5, 9, 9, 3];
        double[] y = [0, 1, 2, 3];

        (double X, double Y)? result = CurveMath.SectionMaxXByY(x, y, _ => true);

        Assert.NotNull(result);
        Assert.Equal(9.0, result.Value.X);
        Assert.Equal(2.0, result.Value.Y); // 后一个 9 的 y
    }

    [Fact]
    public void SectionMaxXByY_ReturnsNull_WhenNoPointMatches()
    {
        Assert.Null(CurveMath.SectionMaxXByY([5, 9], [0, 1], _ => false));
    }

    [Fact]
    public void SectionMinXByY_ReturnsLastMinimum_TieBreak()
    {
        double[] x = [3, 1, 1];
        double[] y = [0, 1, 2];

        (double X, double Y)? result = CurveMath.SectionMinXByY(x, y, _ => true);

        Assert.NotNull(result);
        Assert.Equal(1.0, result.Value.X);
        Assert.Equal(2.0, result.Value.Y); // <= 比较取最后一个最小值
    }

    [Fact]
    public void SectionAverageXByY_MeanOfMatched_AndNullWhenEmpty()
    {
        double[] x = [10, 20, 30, 40];
        double[] y = [0, 1, 2, 3];

        double? avg = CurveMath.SectionAverageXByY(x, y, v => v <= 1); // 命中 y=0,1 → (10+20)/2

        Assert.Equal(15.0, avg);
        Assert.Null(CurveMath.SectionAverageXByY(x, y, _ => false));
    }

    [Fact]
    public void NearestXByY_PicksSmallestDistance_AndNullOnEmpty()
    {
        double[] x = [1, 2, 3];
        double[] y = [0, 10, 20];

        // 距 11 最近是 y=10 → 对应 x=2
        (double X, double Y)? result = CurveMath.NearestXByY(x, y, targetY: 11);

        Assert.NotNull(result);
        Assert.Equal(2.0, result.Value.X);
        Assert.Equal(10.0, result.Value.Y);
        Assert.Null(CurveMath.NearestXByY([], [], 0));
    }
}
