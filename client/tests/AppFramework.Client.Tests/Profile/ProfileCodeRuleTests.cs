using AppFramework.Service.Profile.Models;

namespace AppFramework.Client.Tests.Profile;

/// <summary>
/// 档案序列号规则（所有使用档案的模块通用）的匹配语义护栏：
/// 空规则放行、通配符模式等长且 <c>*</c> 任意字符、正则模式按正则表达式匹配。
/// </summary>
public sealed class ProfileCodeRuleTests
{
    [Theory]
    [InlineData("", false, "ANY-CODE", true)]
    [InlineData(null, false, "ANY-CODE", true)]
    [InlineData("SN****", false, "SN1234", true)]
    [InlineData("SN****", false, "SN123", false)]
    [InlineData("SN****", false, "XN1234", false)]
    [InlineData("*", false, "A", true)]
    [InlineData("**", false, "AB", true)]
    [InlineData("A*C", false, "ABC", true)]
    [InlineData("A*C", false, "AC", false)]
    public void Matches_WildcardMode_RequiresEqualLengthWithStarAnyChar(string? rule, bool regex, string barcode, bool expected)
    {
        Assert.Equal(expected, ProfileCodeRule.Matches(rule, regex, barcode));
    }

    [Theory]
    [InlineData("^SN\\d{4}$", true, "SN1234", true)]
    [InlineData("^SN\\d{4}$", true, "SN123", false)]
    [InlineData("^SN\\d{4}$", true, "sn1234", false)]
    public void Matches_RegexMode_UsesRegularExpression(string rule, bool regex, string barcode, bool expected)
    {
        Assert.Equal(expected, ProfileCodeRule.Matches(rule, regex, barcode));
    }

    [Fact]
    public void Matches_InvalidRegex_ThrowsArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(() => ProfileCodeRule.Matches("^(SN", true, "SN1234"));
    }
}
