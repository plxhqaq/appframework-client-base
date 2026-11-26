using System.IO;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// 需求3（C3）：应用内不再提供版本分支切换——分支由安装器固化，换分支 = 用对应 family 安装包重装。
///
/// 为什么是「源码契约」而不是引用 VM 类型做反射断言：
/// <c>AppFramework</c> 主工程的目标框架是 <c>net10.0-windows10.0.19041.0</c>，
/// 而本测试工程是 <c>net10.0-windows</c>（= windows7.0）——项目引用会被 NuGet 兼容性拒绝（NU1201），
/// 为一条契约断言把测试工程整体抬高 SDK 目标框架不划算。
/// 因此改为对 VM 源码与 XAML 做文本级守护：有人把切换入口加回来（或改回可写分支）就会失败。
/// </summary>
public sealed class VersionUpdateBranchContractTests
{
    private const string ViewModelRelativePath = @"client\AppFramework\ViewModels\Setting\VersionUpdateViewModel.cs";
    private const string ViewRelativePath = @"client\AppFramework\View\Setting\VersionUpdateView.xaml";

    [Fact]
    public void VersionUpdateViewModel_ExposesNoBranchSwitchSurface()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), ViewModelRelativePath));

        // 已删除的切换入口：任何一项回归都意味着「安装后分支固定」这条决策被破坏
        Assert.DoesNotContain("SwitchBranch", source, StringComparison.Ordinal);
        Assert.DoesNotContain("LoadBranchesCommand", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedBranch", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetBranchesAsync", source, StringComparison.Ordinal);

        // 只读展示与检查更新仍然在（删除切换时不得把整页能力砍掉）
        Assert.Contains("CurrentBranchText", source, StringComparison.Ordinal);
        Assert.Contains("CheckUpdateCommand", source, StringComparison.Ordinal);
        Assert.Contains("DownloadAndInstallCommand", source, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionUpdateView_ExposesNoBranchSwitchTab()
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot(), ViewRelativePath));

        // 分支切换页签与按钮的本地化键（资源文件里可能仍留有历史键，但视图不得再引用）
        Assert.DoesNotContain("VU_TabBranch", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("VU_SwitchBranchButton", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("VU_ReloadBranchesButton", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SwitchBranchCommand", xaml, StringComparison.Ordinal);

        // 当前分支仍以只读文本展示
        Assert.Contains("CurrentBranchText", xaml, StringComparison.Ordinal);
    }

    /// <summary>仓库根：从测试输出目录向上查找（…\client\tests\…\bin\Debug\net10.0-windows → 根）。</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "client", "AppFramework", "AppFramework.csproj")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"未能从 {AppContext.BaseDirectory} 向上定位仓库根（client\\AppFramework\\AppFramework.csproj）");
    }
}
