// ============================================================================
//  文件：DeviceFunctionShellGuardrailTests.cs
//  说明：设备功能窗统一外壳（痛点三 / U3）的源码护栏。
//        8 个硬件 .UI 工程曾各自复制「Grid Margin=4 + 顶部状态条」外壳，改一处漏七处；
//        现统一为 DeviceFunctionShell，本测试钉住三件事：
//          · 每个设备窗都用外壳作为最外层（标题/状态进 Title/HeaderExtra，正文进 Body）；
//          · 复制外壳不得回流（旧顶部条写法与 Grid Margin=4 不再出现）；
//          · 正文是填充布局/内层列表，外壳必须让高度（BodyScrollable=False），防止嵌套滚动破坏虚拟化。
// ============================================================================

namespace AppFramework.Client.Tests.Modules;

/// <summary>8 个设备功能窗的 DeviceFunctionShell 外壳护栏。</summary>
public sealed class DeviceFunctionShellGuardrailTests
{
    /// <summary>仓库根锚文件（仓库根无 .sln，用宿主导项目定位）</summary>
    private const string RootAnchorRelativePath = @"client\AppFramework\AppFramework.csproj";

    /// <summary>U3 收编的 8 个设备功能窗（与方案文档 §5.3 U3 清单一致）。</summary>
    private static readonly string[] ShellViews =
    [
        @"client\AppFramework.Hardware.DataAcquisition.UI\Views\CollectorDeviceWindowView.xaml",
        @"client\AppFramework.Hardware.Scan.UI\Views\ScanDeviceWindowView.xaml",
        @"client\AppFramework.Hardware.PLC.UI\Views\PlcDeviceWindowView.xaml",
        @"client\AppFramework.Hardware.Instrument.TH9110.UI\Views\Th9110PanelView.xaml",
        @"client\AppFramework.Hardware.Instrument.TH2690.UI\Views\Th2690DiagnosticsView.xaml",
        @"client\AppFramework.Hardware.Instrument.TH2518A30.UI\Views\Th2518A30ConsoleView.xaml",
        @"client\AppFramework.Hardware.Instrument.LcrSerial.UI\LcrSerialConsoleView.xaml",
    ];

    [Fact]
    public void DeviceFunctionWindows_UseShellAsOuterFrame()
    {
        string instrumentPageRelative = @"client\AppFramework.UI\Controls\InstrumentFunctionPage.xaml";
        string instrumentPageXaml = File.ReadAllText(Path.Combine(RepoRoot(), instrumentPageRelative));
        foreach (string relative in ShellViews)
        {
            string xaml = File.ReadAllText(Path.Combine(RepoRoot(), relative));
            bool usesInstrumentPage = xaml.Contains("<ui:InstrumentFunctionPage", StringComparison.Ordinal);
            string shellXaml = usesInstrumentPage ? instrumentPageXaml : xaml;

            Assert.True(
                usesInstrumentPage
                    || xaml.Contains("<ui:DeviceFunctionShell", StringComparison.Ordinal)
                    || xaml.Contains("<controls:DeviceFunctionShell", StringComparison.Ordinal),
                $"{relative} 未以 DeviceFunctionShell 或统一仪表功能页作为设备窗外壳");
            Assert.Contains("DeviceFunctionShell.Body", shellXaml, StringComparison.Ordinal);

            // 复制外壳不得回流：旧顶部状态条（满宽 SecondaryRegionBrush）与 Grid Margin=4 都已迁入外壳
            Assert.DoesNotContain(
                @"Padding=""12"" CornerRadius=""6"" Background=""{DynamicResource SecondaryRegionBrush}""",
                xaml,
                StringComparison.Ordinal);
            Assert.DoesNotContain(@"<Grid Margin=""4""", xaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DeviceFunctionWindows_LetBodyOwnScrolling()
    {
        // 正文均为填充布局或自带滚动/虚拟化的列表：外壳再套一层滚动会把高度测成无限，列表不再虚拟化
        string instrumentPageXaml = File.ReadAllText(
            Path.Combine(RepoRoot(), @"client\AppFramework.UI\Controls\InstrumentFunctionPage.xaml"));
        foreach (string relative in ShellViews)
        {
            string xaml = File.ReadAllText(Path.Combine(RepoRoot(), relative));
            string effective = xaml.Contains("<ui:InstrumentFunctionPage", StringComparison.Ordinal)
                ? instrumentPageXaml
                : xaml;
            Assert.Contains(@"BodyScrollable=""False""", effective, StringComparison.Ordinal);
        }
    }

    /// <summary>仓库根：从测试输出目录向上查找（以 client\AppFramework\AppFramework.csproj 为锚）。</summary>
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
