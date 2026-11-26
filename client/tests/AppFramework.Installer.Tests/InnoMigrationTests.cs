using AppFramework.Installer.Engine;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// G2-12：InnoMigration 迁移路径测试。
/// 覆盖两个可确定性验证的部分：
/// 1. ParseCommand（拆解卸载器命令串——纯函数）
/// 2. SilentUninstallLegacy 的降级路径（注册表无旧 Inno 键时静默返回，不抛异常）
/// 
/// "注册表有旧键 + 卸载器存在"的完整迁移路径需 VM 预装 Inno 版才能验证，
/// 此处以集成占位标注，属于冒烟清单人工复验项。
/// </summary>
public class InnoMigrationTests
{
    // ===== ParseCommand：带引号路径 =====

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /SILENT",
        "C:\\Program Files\\App\\unins000.exe", "/SILENT")]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /SILENT /NORESTART",
        "C:\\Program Files\\App\\unins000.exe", "/SILENT /NORESTART")]
    [InlineData("\"D:\\Apps\\Setup\\unins000.exe\"",
        "D:\\Apps\\Setup\\unins000.exe", "")]
    public void ParseCommand_QuotedPath_ExtractsCorrectly(string input, string expectedFile, string expectedArgs)
    {
        var (file, args) = InnoMigration.ParseCommand(input);
        Assert.Equal(expectedFile, file);
        Assert.Equal(expectedArgs, args);
    }

    // ===== ParseCommand：无引号路径（不含空格） =====

    [Theory]
    [InlineData("C:\\Apps\\unins000.exe /SILENT", "C:\\Apps\\unins000.exe", "/SILENT")]
    [InlineData("C:\\Apps\\unins000.exe /VERYSILENT /SUPPRESSMSGBOXES",
        "C:\\Apps\\unins000.exe", "/VERYSILENT /SUPPRESSMSGBOXES")]
    [InlineData("C:\\Apps\\unins000.exe", "C:\\Apps\\unins000.exe", "")]
    public void ParseCommand_UnquotedPath_ExtractsCorrectly(string input, string expectedFile, string expectedArgs)
    {
        var (file, args) = InnoMigration.ParseCommand(input);
        Assert.Equal(expectedFile, file);
        Assert.Equal(expectedArgs, args);
    }

    // ===== ParseCommand：前导/尾随空格 =====

    [Fact]
    public void ParseCommand_LeadingWhitespace_Trimmed()
    {
        var (file, args) = InnoMigration.ParseCommand("  \"C:\\Test\\unins000.exe\" /SILENT  ");
        Assert.Equal("C:\\Test\\unins000.exe", file);
        Assert.Equal("/SILENT", args);
    }

    // ===== ParseCommand：边界情况 =====

    [Fact]
    public void ParseCommand_OnlyQuotes_ReturnsGracefully()
    {
        // 病态输入：只有左引号无右引号 → 回退到空格分割
        var (file, args) = InnoMigration.ParseCommand("\"unquoted");
        // 无闭合引号，走空格分割逻辑
        Assert.Equal("\"unquoted", file);
        Assert.Equal("", args);
    }

    [Fact]
    public void ParseCommand_EmptyString_ReturnsEmpty()
    {
        var (file, args) = InnoMigration.ParseCommand("");
        Assert.Equal("", file);
        Assert.Equal("", args);
    }

    // ===== SilentUninstallLegacy：无旧 Inno 注册表键时静默降级 =====

    [Fact]
    public void SilentUninstallLegacy_NoLegacyKey_ReturnsWithoutThrowing()
    {
        // 在开发机上通常不存在旧 Inno 注册表键（AppId GUID 特定）
        // 本测试验证方法不会抛异常且正常返回
        var ctx = CreateMinimalContext();
        // 不应抛任何异常
        Exception? ex = Record.Exception(() => InnoMigration.SilentUninstallLegacy(ctx));
        Assert.Null(ex);
    }

    [Fact]
    public void SilentUninstallLegacy_GracefulDegradation_WithTempLogger()
    {
        // 验证方法在无旧键时不写任何日志（或至少不抛）
        var logger = new InstallerLogger();
        var lines = new List<string>();
        logger.LineLogged += line => lines.Add(line);

        var ctx = CreateMinimalContext(logger);
        InnoMigration.SilentUninstallLegacy(ctx);

        // 无旧键 → 方法立即 return，无任何日志输出
        // （若机器上确有旧 Inno 键则可能有日志，但不会抛异常）
        Assert.DoesNotContain(lines, l => l.Contains("ERROR", StringComparison.Ordinal));
    }

    // ===== 辅助：构造最小 InstallContext =====

    private static InstallContext CreateMinimalContext(InstallerLogger? logger = null)
    {
        logger ??= new InstallerLogger();
        return new InstallContext
        {
            Manifest = new InstallManifest(),
            Logger = logger,
            Options = CommandLineOptions.Parse([]),
            InstallDirectory = Path.GetTempPath(),
            SourceDirectory = Path.GetTempPath(),
            WorkDirectory = Path.GetTempPath(),
            Version = "1.0.0",
            SetupExePath = Path.Combine(Path.GetTempPath(), "Setup-test.exe"),
            UninstallCopyPath = Path.Combine(Path.GetTempPath(), "Uninstall", "Uninstall.exe"),
        };
    }
}
