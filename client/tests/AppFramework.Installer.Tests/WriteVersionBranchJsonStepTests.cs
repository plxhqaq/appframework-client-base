using System.Text.Json;
using AppFramework.Installer.Engine;
using AppFramework.Installer.Engine.Steps;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// ST-18：WriteVersionBranchJsonStep 写盘测试。{app}\VersionBranch.json 是安装器与
/// 客户端 InstallerBranchSelection 的跨程序契约：键名（camelCase）或空数组语义一旦漂移，
/// 「装机按家族裁剪」即静默失效——本测试锁死这两点与「未选家族不写文件」。
/// </summary>
public sealed class WriteVersionBranchJsonStepTests : IDisposable
{
    private readonly string _installDir =
        Path.Combine(Path.GetTempPath(), "appfw-branch-step", Guid.NewGuid().ToString("N"));

    public WriteVersionBranchJsonStepTests()
    {
        Directory.CreateDirectory(_installDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_installDir))
            {
                Directory.Delete(_installDir, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理尽力而为，不影响用例结论
        }
    }

    [Fact]
    public void Execute_NoBranchSelection_WritesNothing()
    {
        var logger = new InstallerLogger();
        var lines = new List<string>();
        logger.LineLogged += lines.Add;

        new WriteVersionBranchJsonStep().Execute(CreateContext(logger, branch: null), CreateStep());

        Assert.False(File.Exists(BranchFilePath));
        Assert.Contains(lines, l => l.Contains("保留既有版本分支配置", StringComparison.Ordinal));
    }

    [Fact]
    public void Execute_HipotSelection_WritesCamelCaseContract()
    {
        new WriteVersionBranchJsonStep().Execute(
            CreateContext(new InstallerLogger(),
                new BranchSelection("hipot", "绝缘耐压", ["HipotTest"], ["TH9110", "ScanUsb"], "绝缘耐压测试")),
            CreateStep());

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(BranchFilePath));
        JsonElement root = doc.RootElement;
        Assert.Equal("hipot", root.GetProperty("currentBranch").GetString());
        Assert.Equal("绝缘耐压", root.GetProperty("currentBranchDisplayName").GetString());
        Assert.Equal("绝缘耐压测试", root.GetProperty("productName").GetString());
        Assert.Equal(new[] { "HipotTest" },
            root.GetProperty("enabledModuleIds").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(new[] { "TH9110", "ScanUsb" },
            root.GetProperty("enabledHardwareIds").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public void Execute_FullFamily_WritesEmptyArrays()
    {
        new WriteVersionBranchJsonStep().Execute(
            CreateContext(new InstallerLogger(), new BranchSelection("full", "全功能", [], [], "综合测试平台")),
            CreateStep());

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(BranchFilePath));
        Assert.Empty(doc.RootElement.GetProperty("enabledModuleIds").EnumerateArray());
        Assert.Empty(doc.RootElement.GetProperty("enabledHardwareIds").EnumerateArray());
    }

    // ===== 辅助 =====

    private string BranchFilePath => Path.Combine(_installDir, InstallerConstants.VersionBranchFileName);

    private InstallContext CreateContext(InstallerLogger logger, BranchSelection? branch) => new()
    {
        Manifest = new InstallManifest(),
        Logger = logger,
        Options = CommandLineOptions.Parse([]),
        InstallDirectory = _installDir,
        SourceDirectory = Path.GetTempPath(),
        WorkDirectory = Path.GetTempPath(),
        Version = "1.0.0",
        SetupExePath = Path.Combine(Path.GetTempPath(), "Setup-test.exe"),
        UninstallCopyPath = Path.Combine(Path.GetTempPath(), "Uninstall", "Uninstall.exe"),
        BranchSelection = branch,
    };

    private static StepDef CreateStep() => new()
    {
        Id = "write_version_branch",
        Type = "WriteVersionBranchJson",
        Target = "{app}\\VersionBranch.json",
        DisplayName = "正在写入版本分支配置…",
    };
}
