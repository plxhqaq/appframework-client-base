using AppFramework.Installer.Engine;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 对外产品名解析：清单 productName 优先、按 family id 静态回退、
/// 未知分支保唯一（防同机多分支快捷方式互相覆盖），且任何取值都不含 AppFramework 前缀。
/// </summary>
public sealed class ProductNamesTests
{
    [Theory]
    [InlineData("torque", "扭矩虚位测试")]
    [InlineData("hipot", "绝缘耐压测试")]
    [InlineData("full", "综合测试平台")]
    [InlineData("HIPOT", "绝缘耐压测试")]
    [InlineData("resistance", "电容电阻测试")]
    [InlineData("RESISTANCE", "电容电阻测试")]
    [InlineData("motor", "电机综合测试")]
    [InlineData("MOTOR", "电机综合测试")]
    public void Lookup_KnownFamilies_ReturnChineseProductName(string familyId, string expected) =>
        Assert.Equal(expected, ProductNames.Lookup(familyId));

    [Fact]
    public void Resolve_LicensedResistanceVariant_AppendsSuffixToFamilyFallback()
    {
        const string expected = "电容电阻测试（授权版）";

        Assert.Equal(expected, ProductNames.Resolve("resistance-lic", null));
        Assert.Equal(expected, ProductNames.ResolveKnown("resistance-lic", null));
    }

    [Fact]
    public void Lookup_UnknownOrEmpty_ReturnsNull()
    {
        Assert.Null(ProductNames.Lookup(null));
        Assert.Null(ProductNames.Lookup("  "));
        Assert.Null(ProductNames.Lookup("custom"));
    }

    [Fact]
    public void Resolve_ManifestValueWins() =>
        Assert.Equal("现场自定义产品", ProductNames.Resolve("hipot", "  现场自定义产品  "));

    [Fact]
    public void Resolve_UnknownBranch_AppendsIdToKeepShortcutUnique()
    {
        Assert.Equal("综合测试平台-custom", ProductNames.Resolve("custom", null));
        Assert.Equal("综合测试平台-custom", ProductNames.Resolve("custom", "   "));
    }

    [Fact]
    public void Resolve_EmptyBranch_FallsBackToDefault()
    {
        Assert.Equal(ProductNames.Default, ProductNames.Resolve(null, null));
        Assert.Equal(ProductNames.Default, ProductNames.Resolve("full", null));
    }

    [Fact]
    public void ResolveKnown_UnknownBranch_ReturnsNull() =>
        Assert.Null(ProductNames.ResolveKnown("custom", null));

    [Fact]
    public void Resolve_NeverContainsFrameworkName()
    {
        foreach (string? family in new[] { "torque", "hipot", "full", "custom", null })
        {
            Assert.DoesNotContain("AppFramework", ProductNames.Resolve(family, null), StringComparison.Ordinal);
        }
    }
}
