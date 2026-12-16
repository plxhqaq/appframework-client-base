using System.IO;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// 工位设置模块面板宿主接线契约：新模块的工位专属参数（条码长度/NG 重测/子站地址块/
/// 工站内部心跳）只能经模块面板编辑。宿主必须创建模块面板并渲染在工位卡片中，
/// 保存前校验、保存时写回 ModuleSectionJson；面板 View 复用宿主共享硬件绑定模板。
/// </summary>
public sealed class StationSettingsPanelHostWiringTests
{
    [Fact]
    public void HostView_RendersModulePanelOrFallsBackToDefaultTemplate()
    {
        string xaml = File.ReadAllText(Path.Combine(
            RepoRoot(), "client", "AppFramework", "View", "Setting", "HardwareSettingView.xaml"));

        Assert.Contains("Content=\"{Binding ModuleSettingsPanel}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding ShowsDefaultHardwarePanel", xaml, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding HasModuleSettingsPanel", xaml, StringComparison.Ordinal);
        Assert.Contains("StationHardwareBindingTemplate", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void HostViewModel_CreatesLoadsValidatesAndWritesBackModulePanel()
    {
        string host = File.ReadAllText(Path.Combine(
            RepoRoot(), "client", "AppFramework", "ViewModels", "Setting", "HardwareSettingViewModel.cs"));

        Assert.Contains("CreateStationSettingsPanel(station", host, StringComparison.Ordinal);
        Assert.Contains("panel.Load(", host, StringComparison.Ordinal);
        Assert.Contains("panel.Validate()", host, StringComparison.Ordinal);
        Assert.Contains("panel", host, StringComparison.Ordinal);
        Assert.Contains(".WriteTo(new StationHardwareConfig", host, StringComparison.Ordinal);
    }

    [Fact]
    public void StationSection_InitializesModulePanelOnLoadAndWritesPanelSectionOnSave()
    {
        string section = File.ReadAllText(Path.Combine(
            RepoRoot(), "client", "AppFramework", "ViewModels", "Setting", "StationSectionViewModel.cs"));

        Assert.Contains("_p.InitializeStationModulePanel(item);", section, StringComparison.Ordinal);
        Assert.Contains("station.SettingsPanel is IStationSettingsPanel panel", section, StringComparison.Ordinal);
        Assert.Contains("config = panel.WriteTo(config);", section, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AppFramework.Module.Capacitance.UI/Views/CapacitanceStationSettingsPanelView.xaml")]
    [InlineData("AppFramework.Module.InsulationResistance.UI/Views/InsulationResistanceStationSettingsPanelView.xaml")]
    [InlineData("AppFramework.Module.InternalResistance.UI/Views/InternalResistanceStationSettingsPanelView.xaml")]
    public void ModulePanelView_ReusesSharedHardwareBindingTemplate(string relativePath)
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot(), "client", relativePath));

        Assert.Contains("Content=\"{Binding Hardware}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ContentTemplate=\"{DynamicResource StationHardwareBindingTemplate}\"", xaml, StringComparison.Ordinal);
    }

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
