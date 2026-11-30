using AppFramework.Core.AppInfo;

namespace AppFramework.Client.Tests.AppInfo;

/// <summary>
/// 对外产品名解析（AppProductName）契约：
/// 安装侧载 productName 优先 → 按安装分支静态回退 → 默认「综合测试平台」；
/// 任何取值都不含 AppFramework 框架前缀，侧载损坏绝不抛异常。
/// </summary>
public sealed class AppProductNameTests
{
    [Theory]
    [InlineData("torque", "扭矩虚位测试")]
    [InlineData("hipot", "绝缘耐压测试")]
    [InlineData("full", "综合测试平台")]
    [InlineData("HIPOT", "绝缘耐压测试")]
    // 产品身份键 full-lic：先剥 -lic 再按家族映射，并追加「（授权版）」（两个变体同在任务栏时可区分）
    [InlineData("full-lic", "综合测试平台（授权版）")]
    [InlineData("torque-lic", "扭矩虚位测试（授权版）")]
    [InlineData("HIPOT-LIC", "绝缘耐压测试（授权版）")]
    [InlineData("resistance", "电容电阻测试")]
    [InlineData("RESISTANCE", "电容电阻测试")]
    [InlineData("resistance-lic", "电容电阻测试（授权版）")]
    [InlineData("motor", "电机综合测试")]
    [InlineData("MOTOR", "电机综合测试")]
    [InlineData("motor-lic", "电机综合测试（授权版）")]
    public void Lookup_KnownBranches_ReturnChineseProductName(string branch, string expected) =>
        Assert.Equal(expected, AppProductName.Lookup(branch));

    [Fact]
    public void Lookup_UnknownBranch_ReturnsNull()
    {
        Assert.Null(AppProductName.Lookup(null));
        Assert.Null(AppProductName.Lookup("  "));
        Assert.Null(AppProductName.Lookup("custom"));
    }

    [Fact]
    public void ResolveFrom_SidecarValueWins()
    {
        Assert.Equal("现场自定义产品", AppProductName.ResolveFrom("  现场自定义产品  ", "hipot"));
        // 侧载值优先于分支映射：即使分支是 full 也以安装事实为准
        Assert.Equal("扭矩虚位测试", AppProductName.ResolveFrom("扭矩虚位测试", "full"));
        // 安装器会把带后缀的终名写进侧载（productName = ProductNames.Resolve），此时不再重复追加
        Assert.Equal(
            "绝缘耐压测试（授权版）",
            AppProductName.ResolveFrom("绝缘耐压测试（授权版）", "hipot-lic"));
    }

    [Fact]
    public void ResolveFrom_FallsBackToBranchThenDefault()
    {
        Assert.Equal("绝缘耐压测试", AppProductName.ResolveFrom(null, "hipot"));
        Assert.Equal("绝缘耐压测试", AppProductName.ResolveFrom("   ", "hipot"));
        Assert.Equal(AppProductName.Default, AppProductName.ResolveFrom(null, "custom"));
        Assert.Equal(AppProductName.Default, AppProductName.ResolveFrom(null, null));
    }

    [Fact]
    public void ResolveFrom_NeverContainsFrameworkName()
    {
        foreach (string? branch in new[] { "torque", "hipot", "full", "custom", null, "full-lic", "hipot-lic" })
        {
            Assert.DoesNotContain("AppFramework", AppProductName.ResolveFrom(null, branch), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ResolveFrom_LicensedVariantWithoutSidecar_AppendsSuffixOnce()
    {
        string name = AppProductName.ResolveFrom(null, "hipot-lic");
        Assert.Equal("绝缘耐压测试" + AppProductName.LicensedNameSuffix, name);
        // 后缀不得重复叠加（侧载值与回退值都可能已经带后缀）
        Assert.EndsWith(AppProductName.LicensedNameSuffix, name, StringComparison.Ordinal);
        Assert.DoesNotContain(
            AppProductName.LicensedNameSuffix + AppProductName.LicensedNameSuffix,
            name,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ReadSidecarProductName_ReadsCamelCaseAndToleratesBadJson()
    {
        string dir = Path.Combine(Path.GetTempPath(), "appfw-product-name", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string good = Path.Combine(dir, "good.json");
            File.WriteAllText(good, """
                { "currentBranch": "hipot", "productName": "绝缘耐压测试" }
                """);
            Assert.Equal("绝缘耐压测试", AppProductName.ReadSidecarProductName(good));

            string missing = Path.Combine(dir, "missing.json");
            File.WriteAllText(missing, """{ "currentBranch": "hipot" }""");
            Assert.Null(AppProductName.ReadSidecarProductName(missing));

            string broken = Path.Combine(dir, "broken.json");
            File.WriteAllText(broken, "{ not-json ");
            Assert.Null(AppProductName.ReadSidecarProductName(broken));

            Assert.Null(AppProductName.ReadSidecarProductName(Path.Combine(dir, "absent.json")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }
}
