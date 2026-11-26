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
}
