using System.IO;
using AppFramework.Installer.Engine;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 分支隔离契约（安装器侧）：默认安装目录 / ARP 键 / 每用户配置 / 互斥体 / 快捷方式
/// 都必须带分支层，且规范化规则与客户端 <c>AppBranchIdentity</c> 保持一致；
/// 否则不同分支的安装包同机共存时会互相覆盖或误删。
/// </summary>
public sealed class BranchPathsTests
{
    [Theory]
    [InlineData(null, "full")]
    [InlineData("", "full")]
    [InlineData("   ", "full")]
    [InlineData("hipot", "hipot")]
    [InlineData("hipot beta", "hipot_beta")]
    [InlineData("a!b@c#d", "a_b_c_d")]
    [InlineData("System", "full")]        // 与系统库目录名冲突 → full
    [InlineData("TestFramework", "full")] // 与旧版配置目录名冲突 → full
    public void Normalize_FollowsClientRules(string? input, string expected) =>
        Assert.Equal(expected, BranchPaths.Normalize(input));

    [Fact]
    public void Normalize_OverlongBranch_IsTruncatedTo32()
    {
        string normalized = BranchPaths.Normalize(new string('x', 40));
        Assert.Equal(32, normalized.Length);
    }

    [Fact]
    public void DefaultInstallDirFor_AddsBranchLayerUnderAppFramework()
    {
        string hipot = BranchPaths.DefaultInstallDirFor("hipot");
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AppFramework", "hipot"),
            hipot);
        Assert.NotEqual(hipot, BranchPaths.DefaultInstallDirFor("torque"));
    }

    [Fact]
    public void UninstallKeyPathFor_IsIsolatedPerBranch()
    {
        string hipot = BranchPaths.UninstallKeyPathFor("hipot");
        string torque = BranchPaths.UninstallKeyPathFor("torque");
        string full = BranchPaths.UninstallKeyPathFor(null);

        Assert.EndsWith("_hipot", hipot, StringComparison.Ordinal);
        Assert.EndsWith("_torque", torque, StringComparison.Ordinal);
        Assert.EndsWith("_full", full, StringComparison.Ordinal);
        Assert.Equal(3, new[] { hipot, torque, full }.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        // 新键不得与旧版固定键重合（升级兼容依赖两者可区分）
        Assert.NotEqual(InstallerConstants.UninstallKeyPath, full);
    }

    [Fact]
    public void ProductNaming_UsesChineseProductName_NoFrameworkPrefix()
    {
        Assert.Equal(InstallerConstants.AppMutexName + "-hipot", BranchPaths.AppMutexNameFor("hipot"));
        Assert.Equal("绝缘耐压测试", BranchPaths.ShortcutNameFor(ProductNames.Resolve("hipot", null)));
        Assert.Equal("绝缘耐压测试 1.0.0.1",
            BranchPaths.DisplayNameFor(ProductNames.Resolve("hipot", null), "1.0.0.1"));
        // 快捷方式与显示名都不得再出现 AppFramework 前缀
        Assert.DoesNotContain(InstallerConstants.AppName, BranchPaths.ShortcutNameFor(ProductNames.Resolve("hipot", null)), StringComparison.Ordinal);
        Assert.DoesNotContain(InstallerConstants.AppName, BranchPaths.DisplayNameFor(ProductNames.Default, "1.0.0.1"), StringComparison.Ordinal);
    }

    [Fact]
    public void LocalConfigRootFor_IsSiblingOfSystemLibrary_NotLegacyDirectory()
    {
        string hipot = BranchPaths.LocalConfigRootFor("hipot");
        Assert.Equal(Path.Combine(BranchPaths.LocalAppDataRoot, "hipot"), hipot);
        Assert.NotEqual(Path.Combine(BranchPaths.LocalAppDataRoot, InstallerConstants.SystemDirName), hipot);
        Assert.NotEqual(BranchPaths.LegacyLocalConfigRoot, hipot);
        Assert.NotEqual(hipot, BranchPaths.LocalConfigRootFor("torque"));
    }

    [Fact]
    public void ReadRecordedBranch_ReadsManifestAndToleratesLegacyOrMissing()
    {
        string root = Path.Combine(Path.GetTempPath(), "appfw-branch-paths", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string manifest = Path.Combine(root, InstallerConstants.InstalledManifestFileName);

            // 缺失清单
            Assert.Null(BranchPaths.ReadRecordedBranch(root));

            // 新清单：branch 字段可读
            File.WriteAllText(manifest, """{ "version": "1.0.0", "branch": "torque", "files": [] }""");
            Assert.Equal("torque", BranchPaths.ReadRecordedBranch(root));

            // 旧清单：无 branch 字段 → null（由调用方退回上下文解析）
            File.WriteAllText(manifest, """{ "version": "1.0.0", "files": [] }""");
            Assert.Null(BranchPaths.ReadRecordedBranch(root));

            // 清单损坏：不抛（卸载不能因清单损坏中断）
            File.WriteAllText(manifest, "{ not-json");
            Assert.Null(BranchPaths.ReadRecordedBranch(root));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理尽力而为 */ }
        }
    }
}
