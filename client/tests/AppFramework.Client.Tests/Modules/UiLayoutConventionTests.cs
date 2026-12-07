// ============================================================================
//  文件：UiLayoutConventionTests.cs
//  说明：UI 布局规范（docs/wpf-ui-layout-spec.md §4/§5）的源码护栏：
//          · 各模块工位主页面统一用 StationCard 作外框，不得回流手写根 Border 卡片；
//          · 结果状态文本走共享语义色（DarkSuccess/DarkDanger），不得再写裸 Success/Danger 前景；
//          · 模块模板的新页面骨架只组合共享组件（PageHeader/SettingsCard/SettingsActionBar），
//            不得手写卡片描边与底栏（否则模板一复制就把旧写法散播出去）。
// ============================================================================

using System.Text.RegularExpressions;

namespace AppFramework.Client.Tests.Modules;

/// <summary>工位主页外框、结果状态语义色与模块模板组合方式的源码级护栏。</summary>
public sealed class UiLayoutConventionTests
{
    /// <summary>仓库根锚文件（仓库根无 .sln，用宿主导项目定位）</summary>
    private const string RootAnchorRelativePath = @"client\AppFramework\AppFramework.csproj";

    /// <summary>七个工位视图（含宿主通用工位页与右雨刮调试面板）。</summary>
    private static readonly string[] StationViewPaths =
    [
        @"client\AppFramework\View\Home\StationView.xaml",
        @"client\AppFramework.Module.InternalResistance.UI\Views\InternalResistanceStationView.xaml",
        @"client\AppFramework.Module.HipotTest.UI\Views\HipotTestStationView.xaml",
        @"client\AppFramework.Module.ResistanceTest.UI\Views\ResistanceTestStationView.xaml",
        @"client\AppFramework.Module.ServoPress.UI\Views\ServoPressStationView.xaml",
        @"client\AppFramework.Module.RightWiperMotor.UI\Views\RightWiperStationView.xaml",
        @"client\AppFramework.Module.RightWiperMotor.UI\Views\RightWiperDebugPanelView.xaml",
    ];

    /// <summary>七个设置页：不再有标题页头，必须使用共享页签样式或无页签骨架。</summary>
    private static readonly string[] SettingsViewPaths =
    [
        @"client\AppFramework\View\Setting\ConnectionSettingView.xaml",
        @"client\AppFramework\View\Setting\HardwareSettingView.xaml",
        @"client\AppFramework\View\Setting\SoftwareSettingView.xaml",
        @"client\AppFramework\View\Setting\BackupView.xaml",
        @"client\AppFramework\View\Setting\DocumentsView.xaml",
        @"client\AppFramework\View\Setting\VersionUpdateView.xaml",
        @"client\AppFramework\View\Archive\ArchiveSettingView.xaml",
    ];

    /// <summary>渲染结果状态的五个工位视图（右雨刮调试面板无结果态）。</summary>
    private static readonly string[] ResultStateViewPaths =
    [
        @"client\AppFramework.Module.InternalResistance.UI\Views\InternalResistanceStationView.xaml",
        @"client\AppFramework.Module.HipotTest.UI\Views\HipotTestStationView.xaml",
        @"client\AppFramework.Module.ResistanceTest.UI\Views\ResistanceTestStationView.xaml",
        @"client\AppFramework.Module.ServoPress.UI\Views\ServoPressStationView.xaml",
        @"client\AppFramework.Module.RightWiperMotor.UI\Views\RightWiperStationView.xaml",
    ];

    [Theory]
    [MemberData(nameof(StationViewCases))]
    public void StationViews_UseStationCardAsOuterFrame(string path)
    {
        string xaml = ReadRepoFile(path);

        Assert.Contains("<controls:StationCard", xaml, StringComparison.Ordinal);
        // 正文必须是直接子元素：自定义 Body 槽位会把 x:Name 注册到另一命名域（MC3093）
        Assert.DoesNotContain("StationCard.Body", xaml, StringComparison.Ordinal);
        // 根节点再来一张手写 Border 卡片就是回到了规范之前：外框只能有一层，由 StationCard 提供
        Assert.False(
            Regex.IsMatch(xaml, @"^    <Border", RegexOptions.Multiline),
            $"{path} 根节点仍在手写 Border 卡片，应改用 controls:StationCard");
    }

    [Theory]
    [MemberData(nameof(ResultStateViewCases))]
    public void ResultStateText_UseSharedSemanticBrushes(string path)
    {
        string xaml = ReadRepoFile(path);

        // 结果文本语义色统一为暗底可读的 Dark 变体（对应 App.xaml 的 ResultStateText*Style）
        Assert.Contains("DarkSuccessBrush", xaml, StringComparison.Ordinal);
        Assert.Contains("DarkDangerBrush", xaml, StringComparison.Ordinal);
        Regex bareForeground = new(@"Property=""Foreground"" Value=""\{DynamicResource (Success|Danger)Brush\}""");
        Assert.False(bareForeground.IsMatch(xaml), $"{path} 结果文本仍用裸 Success/Danger 前景，应换 Dark 变体");
    }

    [Fact]
    public void TemplateDeviceDebugPanel_IsCardizedWithStationCard()
    {
        string xaml = ReadRepoFile(@"client\AppFramework.Module.Template.UI\Views\TemplateDeviceDebugPanelView.xaml");

        Assert.Contains("<controls:StationCard", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("StationCard.Body", xaml, StringComparison.Ordinal);
        Assert.False(
            Regex.IsMatch(xaml, @"^    <Border", RegexOptions.Multiline),
            "模板调试面板根节点不得手写 Border 卡片");
    }

    [Theory]
    [MemberData(nameof(SettingsViewCases))]
    public void SettingsViews_HaveNoTitleHeader_AndUseSharedSkeleton(string path)
    {
        string xaml = ReadRepoFile(path);

        // 设置页顶部直接是页签/操作按钮；标题页头只留给非设置内容页。
        // 唯一例外：关于页（VersionUpdateView）顶部带放页面标题「关于此应用程序」，
        // 允许标题文本复用 PageHeaderTitleStyle，但旧版整条标题页头（PageHeaderBorderStyle）仍不得回归。
        Assert.DoesNotContain("PageHeaderBorderStyle", xaml, StringComparison.Ordinal);
        if (!path.EndsWith(@"\VersionUpdateView.xaml", StringComparison.Ordinal))
        {
            Assert.DoesNotContain("PageHeaderTitleStyle", xaml, StringComparison.Ordinal);
        }
        // 有页签用共享样式，无页签用 SettingsPageShell；页面不再各自维持 15/50/6
        Assert.True(
            xaml.Contains("SettingsTabControlStyle", StringComparison.Ordinal)
            || xaml.Contains("SettingsPageShell", StringComparison.Ordinal),
            $"{path} 未使用设置页共享骨架");
        Assert.DoesNotContain("TabItem Height=\"50\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Margin=\"0 15 0 0\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void TemplatePageSkeleton_ComposesSharedComponentsOnly()
    {
        string xaml = ReadRepoFile(@"client\AppFramework.Module.Template.UI\Views\TemplatePageSkeletonView.xaml");

        // 顶部操作区 / 内容卡 / 底栏全部来自共享组件，模板只负责组合；不再有标题页头
        Assert.Contains("<ui:SettingsPageShell", xaml, StringComparison.Ordinal);
        Assert.Contains("SettingsPageShell.Top", xaml, StringComparison.Ordinal);
        Assert.Contains("<ui:SettingsCard", xaml, StringComparison.Ordinal);
        Assert.Contains("<ui:SettingsActionBar", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PageHeaderBorderStyle", xaml, StringComparison.Ordinal);
        // 手写卡片描边与自定义底栏按钮都是旧写法，复制模板即扩散
        Assert.DoesNotContain("CornerRadius=", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveButtonControl", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void TemplateTabbedPageSkeleton_UsesSharedTabStyles()
    {
        string xaml = ReadRepoFile(@"client\AppFramework.Module.Template.UI\Views\TemplateTabbedPageSkeletonView.xaml");

        Assert.Contains("SettingsTabControlStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("SettingsTabItemStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("SettingsPageContentStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("<ui:SettingsCard", xaml, StringComparison.Ordinal);
        Assert.Contains("<ui:SettingsActionBar", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PageHeaderBorderStyle", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Margin=\"0 15 0 0\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void StationCard_IsContentControlToKeepPageNamescope()
    {
        // 正文走 ContentControl.Content（直接子元素），页面 x:Name 才对代码后台可见；
        // 退回 UserControl + 自定义 Body DP 会复发 MC3093。
        string source = ReadRepoFile(@"client\AppFramework.UI\Controls\StationCard.cs");
        Assert.Contains("class StationCard : ContentControl", source, StringComparison.Ordinal);
        Assert.DoesNotContain("BodyProperty", source, StringComparison.Ordinal);
    }

    public static TheoryData<string> StationViewCases()
    {
        TheoryData<string> data = [];
        foreach (string path in StationViewPaths)
        {
            data.Add(path);
        }

        return data;
    }

    public static TheoryData<string> SettingsViewCases()
    {
        TheoryData<string> data = [];
        foreach (string path in SettingsViewPaths)
        {
            data.Add(path);
        }

        return data;
    }

    public static TheoryData<string> ResultStateViewCases()
    {
        TheoryData<string> data = [];
        foreach (string path in ResultStateViewPaths)
        {
            data.Add(path);
        }

        return data;
    }

    private static string ReadRepoFile(string repoRelativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot(), repoRelativePath));

    /// <summary>仓库根：从测试输出目录向上查找（以 client\AppFramework\AppFramework.csproj 为锚，仓库根无 .sln）。</summary>
    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, RootAnchorRelativePath)))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未找到仓库根（以 client\\AppFramework\\AppFramework.csproj 为锚）");
    }
}
