using AppFramework.Core.Config.Model.Base;
using AppFramework.Module.Integration;

namespace AppFramework.Client.Tests.Integration;

/// <summary>
/// 重测限制纯判定规则：四种模式的边界（含等号）与「最新不合格」无记录/最新合格分支。
/// </summary>
public sealed class RetestLimitPolicyTests
{
    private static RetestLimitWindow Window(int total, int qualified, int unqualified, bool hasLatest, bool latestOk)
        => new(total, qualified, unqualified, hasLatest, latestOk);

    [Fact]
    public void All_UsesInclusiveLimit()
    {
        Assert.False(RetestLimitPolicy.IsExceeded(RetestLimitMode.All, 3, Window(2, 2, 0, true, true)));
        Assert.True(RetestLimitPolicy.IsExceeded(RetestLimitMode.All, 3, Window(3, 3, 0, true, true)));
    }

    [Fact]
    public void QualifiedOnly_IgnoresUnqualifiedCount()
    {
        Assert.False(RetestLimitPolicy.IsExceeded(RetestLimitMode.QualifiedOnly, 2, Window(10, 1, 9, true, false)));
        Assert.True(RetestLimitPolicy.IsExceeded(RetestLimitMode.QualifiedOnly, 2, Window(10, 2, 8, true, false)));
    }

    [Fact]
    public void UnqualifiedOnly_IgnoresQualifiedCount()
    {
        Assert.False(RetestLimitPolicy.IsExceeded(RetestLimitMode.UnqualifiedOnly, 2, Window(10, 9, 1, true, false)));
        Assert.True(RetestLimitPolicy.IsExceeded(RetestLimitMode.UnqualifiedOnly, 2, Window(10, 8, 2, true, false)));
    }

    [Fact]
    public void LatestUnqualified_NoRecord_Allows()
    {
        Assert.False(RetestLimitPolicy.IsExceeded(RetestLimitMode.LatestUnqualified, 1, Window(0, 0, 0, false, false)));
    }

    [Fact]
    public void LatestUnqualified_LatestQualified_DeniesRegardlessOfCounts()
    {
        Assert.True(RetestLimitPolicy.IsExceeded(RetestLimitMode.LatestUnqualified, 5, Window(1, 1, 0, true, true)));
    }

    [Fact]
    public void LatestUnqualified_LatestNg_UsesUnqualifiedLimit()
    {
        Assert.False(RetestLimitPolicy.IsExceeded(RetestLimitMode.LatestUnqualified, 2, Window(5, 4, 1, true, false)));
        Assert.True(RetestLimitPolicy.IsExceeded(RetestLimitMode.LatestUnqualified, 2, Window(5, 3, 2, true, false)));
    }

    [Fact]
    public void LimitBelowOne_IsClampedToOne()
    {
        Assert.True(RetestLimitPolicy.IsExceeded(RetestLimitMode.All, 0, Window(1, 1, 0, true, true)));
        Assert.True(RetestLimitPolicy.IsExceeded(RetestLimitMode.All, -5, Window(1, 1, 0, true, true)));
        Assert.False(RetestLimitPolicy.IsExceeded(RetestLimitMode.All, 0, Window(0, 0, 0, false, false)));
    }
}
