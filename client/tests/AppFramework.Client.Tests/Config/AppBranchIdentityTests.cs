using System.IO;
using AppFramework.Core.Utils;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// 每用户配置的分支隔离（客户端侧）：
/// 不同安装分支（full/torque/hipot）必须各用一层 <c>%LocalAppData%\AppFramework\{branch}\Config</c>，
/// 不再共用旧版 <c>TestFramework</c> 目录，否则设置会串扰；系统库目录名不得被分支占用。
/// </summary>
public sealed class AppBranchIdentityTests
{
    [Theory]
    [InlineData(null, "full")]
    [InlineData("", "full")]
    [InlineData("   ", "full")]
    [InlineData("hipot", "hipot")]
    [InlineData("hipot beta", "hipot_beta")]
    [InlineData("a!b@c#d", "a_b_c_d")]
    [InlineData("System", "full")]        // 系统库目录：全局共用，不能被分支名占用
    [InlineData("TestFramework", "full")] // 旧版配置目录：不得复用
    public void Normalize_FollowsInstallerRules(string? input, string expected) =>
        Assert.Equal(expected, AppBranchIdentity.Normalize(input));

    [Fact]
    public void Normalize_OverlongBranch_IsTruncatedTo32()
    {
        Assert.Equal(32, AppBranchIdentity.Normalize(new string('x', 40)).Length);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("full", false)]
    [InlineData("hipot", false)]
    [InlineData("full-lic", true)]
    [InlineData("hipot-lic", true)]
    [InlineData("HIPOT-LIC", true)]  // 侧载大小写不敏感，避免手写侧载漏判变体
    public void IsLicensedKey_DetectsLicensedVariant(string? productKey, bool expected) =>
        Assert.Equal(expected, AppBranchIdentity.IsLicensedKey(productKey));

    [Theory]
    [InlineData(null, "full")]
    [InlineData("", "full")]
    [InlineData("full", "full")]
    [InlineData("hipot", "hipot")]
    [InlineData("full-lic", "full")]      // 授权变体只影响隔离，不改变家族（modules/media 判断仍用 family）
    [InlineData("torque-lic", "torque")]
    [InlineData("HIPOT-LIC", "HIPOT")] // 家族保留原大小写（消费方按不敏感比对），但后缀判定不敏感
    [InlineData("-lic", "full")]           // 剥完为空：不能得到空家族，回落默认
    public void GetFamily_StripsLicensedSuffix(string? productKey, string expected) =>
        Assert.Equal(expected, AppBranchIdentity.GetFamily(productKey));

    [Fact]
    public void Normalize_KeepsLicensedProductKey()
    {
        // full-lic 天然合法（字母/数字/-/_），不会被规范化改写，也不会撞上保留名
        Assert.Equal("full-lic", AppBranchIdentity.Normalize("full-lic"));
        Assert.Equal("hipot-lic", AppBranchIdentity.Normalize(" hipot-lic "));
    }

    [Fact]
    public void ResolveFrom_PrefersProductIdentity_ThenSidecar_ThenManifest_ThenAssembly_ThenFull()
    {
        // 无编译期身份（开发机 dotnet run）：侧载优先于程序集家族
        Assert.Equal("hipot", AppBranchIdentity.ResolveFrom(null, "hipot", null, "torque"));
        // 侧载缺失 → 安装器落盘清单的 branch 兜底
        Assert.Equal("torque", AppBranchIdentity.ResolveFrom(null, null, "torque", "hipot"));
        // 侧载与清单都缺 → 宿主程序集元数据
        Assert.Equal("torque", AppBranchIdentity.ResolveFrom(null, "  ", null, "torque"));
        // 全部缺失 → full（旧安装器/独立工具）
        Assert.Equal("full", AppBranchIdentity.ResolveFrom(null, null, null, null));
        // 侧载写坏（非法字符/保留名）时仍走规范化，不产生非法目录
        Assert.Equal("hipot_beta", AppBranchIdentity.ResolveFrom(null, "hipot beta", null, null));
        Assert.Equal("full", AppBranchIdentity.ResolveFrom(null, "System", null, null));
        // 编译期身份是带授权的产品身份键（torque-lic / hipot-lic），整体优先
        Assert.Equal("hipot-lic", AppBranchIdentity.ResolveFrom("hipot-lic", "hipot", null, "hipot"));
    }

    [Fact]
    public void ResolveFrom_CompileTimeIdentity_IsAuthoritativeOverSidecar()
    {
        // 删掉侧载：身份不降级（授权版仍解析成 torque-lic，配置目录与授权证据不漂移）
        Assert.Equal("torque-lic", AppBranchIdentity.ResolveFrom("torque-lic", null, null, "torque"));
        // 侧载被手工改写成同类的不带授权键：仍按二进制身份运行
        Assert.Equal("torque-lic", AppBranchIdentity.ResolveFrom("torque-lic", "torque", null, "torque"));
        // 侧载被改成完全不同的产品线：同样以二进制身份为准
        Assert.Equal("torque-lic", AppBranchIdentity.ResolveFrom("torque-lic", "hipot-lic", "hipot", "torque"));
        // 安装器落盘清单被改也不能夺权
        Assert.Equal("hipot-lic", AppBranchIdentity.ResolveFrom("hipot-lic", null, "torque", "hipot"));
        // 编译期身份本身也要规范化（保留名/空白不产生非法目录）
        Assert.Equal("full", AppBranchIdentity.ResolveFrom("System", "torque", null, "hipot"));
        // 编译期身份为空白 = 未注入，等同于没有（开发机），继续往下走侧载
        Assert.Equal("torque", AppBranchIdentity.ResolveFrom("   ", "torque", null, "hipot"));
    }

    [Fact]
    public void ProductIdentityMetadataKey_MatchesCsprojMetadata()
    {
        // 键名必须与 AppFramework.csproj 的 AssemblyMetadata Include 一致，否则打包注入读不到
        Assert.Equal("ProductIdentity", AppBranchIdentity.ProductIdentityMetadataKey);
    }

    [Fact]
    public void ConfigDirectory_IsUnderBranchLayer_NotLegacyDirectory()
    {
        Assert.Equal(
            Path.Combine(AppBranchIdentity.LocalAppDataRoot, AppBranchIdentity.Current, "Config"),
            AppBranchIdentity.ConfigDirectory);

        // 绝不能落在系统库层（AppFramework\System）或旧版 TestFramework 目录
        Assert.DoesNotContain(
            Path.DirectorySeparatorChar + AppPathPlaceholder.SystemDirectoryName + Path.DirectorySeparatorChar,
            AppBranchIdentity.ConfigDirectory + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(
            Path.Combine(AppBranchIdentity.LocalAppDataRoot, AppBranchIdentity.LegacyLocalConfigDirectoryName, "Config"),
            AppBranchIdentity.ConfigDirectory);
    }

    [Fact]
    public void ConfigDirectory_IsolatesPerProductKey()
    {
        // 带授权与不带授权是两个独立产品：配置根目录按 productKey 再分一层，互不覆盖
        string current = AppBranchIdentity.ConfigDirectory;
        Assert.Equal(
            Path.Combine(AppBranchIdentity.LocalAppDataRoot, AppBranchIdentity.Current, "Config"),
            current);
        Assert.Equal(
            Path.Combine(AppBranchIdentity.LocalAppDataRoot, AppBranchIdentity.Family + AppBranchIdentity.LicensedVariantSuffix, "Config") == current,
            AppBranchIdentity.IsLicensed);
    }
}
