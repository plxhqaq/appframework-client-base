using AppFramework.Data.Processing.Models;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 范围串解析护栏。混合边界（"[0,5)"、"(0,5]"）是老档案与范围编辑器都会产生的写法；
/// 编辑期格式校验（<c>GraphNodeViewModel.IsRangeTextValid</c>）已改为复用本解析器，
/// 因此这里锁住的「单段解析口径」同时就是「手填范围被判成格式错误」的回归护栏。
/// </summary>
public sealed class RangeCollectionTests
{
    [Theory]
    [InlineData("[0,5]", true, true)]
    [InlineData("(0,5)", false, false)]
    [InlineData("[0,5)", true, false)]
    [InlineData("(0,5]", false, true)]
    [InlineData("0,5", true, true)]
    public void TryParseSegment_AcceptsMixedBrackets(string text, bool lowInclusive, bool highInclusive)
    {
        Assert.True(RangeCollection.TryParseSegment(text, out RangeSegment? segment));
        Assert.NotNull(segment);
        Assert.Equal(0d, segment.Low);
        Assert.Equal(5d, segment.High);
        Assert.Equal(lowInclusive, segment.LowInclusive);
        Assert.Equal(highInclusive, segment.HighInclusive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("a,b")]
    [InlineData("[0,]")]
    [InlineData("[,5]")]
    public void TryParseSegment_RejectsMalformedText(string text)
        => Assert.False(RangeCollection.TryParseSegment(text, out _));

    [Fact]
    public void TryParseSegment_MissingClosingBracket_StaysLenient()
    {
        // 与运行时解析同一口径：只写了下界括号也照旧按闭区间理解，不为它报格式错误
        Assert.True(RangeCollection.TryParseSegment("[0,5", out RangeSegment? segment));
        Assert.NotNull(segment);
        Assert.True(segment.LowInclusive);
        Assert.True(segment.HighInclusive);
    }

    [Fact]
    public void Parse_MixedBracketSegments_KeepEverySegment()
    {
        RangeCollection collection = RangeCollection.Parse("[0,5);(10,20]");

        Assert.Equal(2, collection.Segments.Count);
        Assert.True(collection.IsInRange(0d));
        Assert.False(collection.IsInRange(5d));
        Assert.False(collection.IsInRange(10d));
        Assert.True(collection.IsInRange(20d));
    }

    [Fact]
    public void Offset_ShiftsBounds_AndKeepsInclusivity()
    {
        // 区间统计增强的「参考点作原点」走整体平移（旧程序 RangeModel.AddOffset 口径）。
        // 1.7 - 1.8 = -0.10000000000000009：改成「先减偏移再比较」会把端点值 1.7/1.9 漏掉。
        RangeCollection shifted = RangeCollection.Parse("[-0.1,0.1]").Offset(1.8);

        Assert.True(shifted.IsInRange(1.7));
        Assert.True(shifted.IsInRange(1.9));
        Assert.False(shifted.IsInRange(1.6));

        RangeCollection mixed = RangeCollection.Parse("(0,1);[2,3)").Offset(-5);
        Assert.Equal("(-5,-4);[-3,-2)", mixed.ToString());
        Assert.False(mixed.IsInRange(-4d));
        Assert.True(mixed.IsInRange(-3d));
        Assert.False(mixed.IsInRange(-2d));
    }

    [Fact]
    public void Offset_RoundsBoundsToLegacyG15_SoOpenBoundaryStaysExcluded()
    {
        // 现场回归：Z3+3(去) 的区间 (2.9,3.1) 以参考点 0.2 平移后，上界 3.1+0.2 = 3.3000000000000003。
        // 旧程序把范围串回去时 double.ToString() 只保留 15 位有效数字，上界回到 3.3，
        // 开区间端点 3.3 被排除（老程序结果 98.829@3.2）；不平滑的话会多算 3.3 的点（99.607@3.3）。
        RangeCollection shifted = RangeCollection.Parse("(2.9,3.1)").Offset(0.2);

        Assert.False(shifted.IsInRange(3.3));
        Assert.True(shifted.IsInRange(3.2));
    }

    [Fact]
    public void Offset_ZeroOrEmpty_ReturnsSameInstance()
    {
        RangeCollection empty = RangeCollection.Parse(string.Empty);
        Assert.Same(empty, empty.Offset(10));

        RangeCollection origin = RangeCollection.Parse("[0,5]");
        Assert.Same(origin, origin.Offset(0));
    }
}
