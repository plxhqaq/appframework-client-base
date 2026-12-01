using System.IO.Compression;
using AppFramework.Installer.Engine;
using AppFramework.Installer.Engine.Steps;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// ExtractZip（ADB 绿色工具解压）护栏：stripFirstDirectory 摊平顶层目录、逐文件记入已装清单、
/// zip-slip 拒绝、目标必须在安装目录内；缺媒体时引擎告警跳过而不是硬失败。
/// </summary>
public sealed class ExtractZipStepTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "appfw-extractzip", Guid.NewGuid().ToString("N"));
    private readonly string _appDir;
    private readonly string _mediaDir;

    public ExtractZipStepTests()
    {
        _appDir = Path.Combine(_root, "app");
        _mediaDir = Path.Combine(_root, "media");
        Directory.CreateDirectory(_appDir);
        Directory.CreateDirectory(_mediaDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // 临时目录清理尽力而为
        }
    }

    [Fact]
    public void Execute_StripsFirstDirectory_RecordsInstalledFiles_SkipsTopLevelLooseFiles()
    {
        string zip = Path.Combine(_mediaDir, "ADB", "platform-tools.zip");
        WriteZip(zip,
            ("platform-tools/adb.exe", "adb"),
            // 反斜杠分隔（Windows CreateFromDirectory 生成的 zip 常见），解压前须归一为 '/'
            ("platform-tools\\lib\\AdbWinApi.dll", "dll"),
            ("README.txt", "top-level"));

        var ctx = CreateContext("drv_adb");
        new ExtractZipStep().Execute(ctx, AdbStep(stripFirstDirectory: true));

        Assert.Equal("adb", File.ReadAllText(Path.Combine(_appDir, "adb", "adb.exe")));
        Assert.Equal("dll", File.ReadAllText(Path.Combine(_appDir, "adb", "lib", "AdbWinApi.dll")));
        Assert.False(File.Exists(Path.Combine(_appDir, "adb", "README.txt")));
        Assert.False(Directory.Exists(Path.Combine(_appDir, "adb", "platform-tools")));

        Assert.Contains("adb/adb.exe", ctx.InstalledFiles);
        Assert.Contains("adb/lib/AdbWinApi.dll", ctx.InstalledFiles);
        Assert.DoesNotContain("adb/README.txt", ctx.InstalledFiles);
    }

    [Fact]
    public void Execute_ZipSlipEntry_ThrowsAndWritesNothingOutsideTarget()
    {
        string zip = Path.Combine(_mediaDir, "ADB", "platform-tools.zip");
        WriteZip(zip, ("../evil.txt", "evil"));

        var ctx = CreateContext("drv_adb");

        Assert.Throws<InstallStepException>(() =>
            new ExtractZipStep().Execute(ctx, AdbStep(stripFirstDirectory: false)));
        Assert.False(File.Exists(Path.Combine(_appDir, "evil.txt")));
    }

    [Fact]
    public void Execute_TargetOutsideInstallDirectory_Throws()
    {
        string zip = Path.Combine(_mediaDir, "ADB", "platform-tools.zip");
        WriteZip(zip, ("platform-tools/adb.exe", "adb"));

        StepDef step = AdbStep(stripFirstDirectory: true);
        step.Target = Path.Combine(_root, "outside", "adb");

        Assert.Throws<InstallStepException>(() => new ExtractZipStep().Execute(CreateContext("drv_adb"), step));
    }

    [Fact]
    public void Engine_MissingZip_WarnsAndSkipsInsteadOfFailing()
    {
        // 平台组合包可能不下发 drv_adb 媒体：按缺介质告警跳过，绝不当成已装或硬失败
        var logger = new InstallerLogger();
        List<string> lines = [];
        logger.LineLogged += lines.Add;

        InstallContext ctx = CreateContext("drv_adb", logger);
        ctx.Manifest.Steps.Add(AdbStep(stripFirstDirectory: true));

        new InstallEngine().Run(ctx, null);

        Assert.Contains(lines, l => l.Contains("缺少安装介质") && l.Contains("media/ADB/platform-tools.zip"));
        Assert.False(Directory.Exists(Path.Combine(_appDir, "adb")));
    }

    private static StepDef AdbStep(bool stripFirstDirectory) => new()
    {
        Id = "extract_adb",
        Type = "ExtractZip",
        Component = "drv_adb",
        DisplayName = "正在解压 ADB 驱动…",
        Source = "media/ADB/platform-tools.zip",
        Target = "{app}\\adb",
        StripFirstDirectory = stripFirstDirectory,
    };

    /// <summary>引擎缺媒体用例会向 Manifest.Steps 追加步骤，故每次返回独立清单。</summary>
    private InstallContext CreateContext(string component, InstallerLogger? logger = null) => new()
    {
        Manifest = new InstallManifest(),
        Logger = logger ?? new InstallerLogger(),
        Options = CommandLineOptions.Parse([]),
        InstallDirectory = _appDir,
        SourceDirectory = _root,
        WorkDirectory = _root,
        MediaRoot = _mediaDir,
        Version = "1.0.0",
        SetupExePath = Path.Combine(_root, "AppFramework-Setup.exe"),
        UninstallCopyPath = Path.Combine(_appDir, "Uninstall", "Uninstall.exe"),
        SelectedComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { component },
    };

    private static void WriteZip(string path, params (string Name, string Content)[] entries)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using FileStream fs = File.Create(path);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach ((string name, string content) in entries)
        {
            ZipArchiveEntry entry = archive.CreateEntry(name);
            using StreamWriter writer = new(entry.Open());
            writer.Write(content);
        }
    }
}
