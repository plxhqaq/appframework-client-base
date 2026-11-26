using AppFramework.Installer.Engine;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 存盘目录约定：自定义存盘路径固定追加老程序的总目录名「每日测试数据」。
/// 为什么值得测：这条路径会写进 {app}\DataLocations.json 并被客户端首次启动种入软件设置，
/// 追加规则一旦写成「无脑拼接」或「跳过不必要」，现场会出现 ...\每日测试数据\每日测试数据 或
/// 与老程序目录不一致（历史数据迁移/共享盘按总目录名找）。
/// </summary>
public sealed class SaveDataPathTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AppendDailyDataDir_BlankPath_StaysBlank(string? input)
    {
        Assert.Equal(input, SaveDataPath.AppendDailyDataDir(input));
    }

    [Fact]
    public void AppendDailyDataDir_CustomRoot_AppendsDailyDataDir()
    {
        string result = SaveDataPath.AppendDailyDataDir(@"D:\data")!;

        Assert.Equal(Path.Combine(@"D:\data", InstallerConstants.DailyDataDirName), result);
    }

    [Fact]
    public void AppendDailyDataDir_AlreadyEndsWithDailyDataDir_DoesNotDuplicate()
    {
        string existing = Path.Combine(@"D:\data", InstallerConstants.DailyDataDirName);

        Assert.Equal(existing, SaveDataPath.AppendDailyDataDir(existing));
        // 带尾分隔符也应识别为同一目录，重装/手选不会套两层
        Assert.Equal(existing, SaveDataPath.AppendDailyDataDir(existing + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void AppendDailyDataDir_IsIdempotent()
    {
        string once = SaveDataPath.AppendDailyDataDir(@"E:\Tests")!;

        Assert.Equal(once, SaveDataPath.AppendDailyDataDir(once));
    }

    [Fact]
    public void ResolveDirectory_CustomSavePath_Wins()
    {
        InstallContext ctx = CreateContext(saveFilePath: @"D:\data\每日测试数据");

        Assert.Equal(@"D:\data\每日测试数据", SaveDataPath.ResolveDirectory(ctx));
    }

    [Fact]
    public void ResolveDirectory_NoCustomSavePath_UseAppDefaultPayloadDir()
    {
        InstallContext ctx = CreateContext(saveFilePath: null);

        Assert.Equal(
            Path.Combine(ctx.InstallDirectory, InstallerConstants.DataDirName, InstallerConstants.PayloadDirName),
            SaveDataPath.ResolveDirectory(ctx));
    }

    [Fact]
    public void ResolveShortcutName_PrefixesProductNameAndLeafDirectory()
    {
        InstallContext ctx = CreateContext(saveFilePath: Path.Combine(@"D:\data", InstallerConstants.DailyDataDirName));

        string name = SaveDataPath.ResolveShortcutName(ctx, SaveDataPath.ResolveDirectory(ctx));

        Assert.Equal(ctx.ProductName + "-" + InstallerConstants.DailyDataDirName, name);
    }

    private static InstallContext CreateContext(string? saveFilePath) => new()
    {
        Manifest = new InstallManifest(),
        Logger = new InstallerLogger(),
        Options = CommandLineOptions.Parse([]),
        InstallDirectory = @"C:\Program Files\AppFramework\full",
        SourceDirectory = Path.GetTempPath(),
        WorkDirectory = Path.GetTempPath(),
        Version = "1.0.0",
        SetupExePath = Path.Combine(Path.GetTempPath(), "Setup-test.exe"),
        UninstallCopyPath = Path.Combine(Path.GetTempPath(), "Uninstall", "Uninstall.exe"),
        SaveFilePath = saveFilePath,
    };
}
