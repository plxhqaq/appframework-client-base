using System.Text.Json;
using AppFramework.Installer.Engine;
using AppFramework.Installer.Engine.Steps;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 需求1（数据保留）安装器侧回归：
/// 1) 升级/重装不改写语义一致的侧载（DataLocations.json / VersionBranch.json）；
/// 2) 换家族重装清理旧分支专属文件，但绝不碰 {app}\Data；
/// 3) 卸载 keep=true 保留 {app}\Data 与每用户配置，keep=false 才删（系统库永不删）；
/// 4) 安装目录收尾只删空目录（回归：不得递归删掉默认保留的 {app}\Data）。
/// </summary>
public sealed class InstallerRetentionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "appfw-retention", Guid.NewGuid().ToString("N"));
    private readonly string _appDir;
    private readonly string _payloadDir;
    private readonly string _localRoot;
    private readonly string _systemRoot;

    public InstallerRetentionTests()
    {
        _appDir = Path.Combine(_root, "app");
        _payloadDir = Path.Combine(_root, "payload");
        _localRoot = Path.Combine(_root, "local", "TestFramework");
        _systemRoot = Path.Combine(_root, "local", "System");
        Directory.CreateDirectory(_appDir);
        Directory.CreateDirectory(_payloadDir);
        Directory.CreateDirectory(_localRoot);
        Directory.CreateDirectory(_systemRoot);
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

    // ===== 1) 升级不碰侧载 =====

    [Fact]
    public void WriteDataLocationsJson_EquivalentContent_SkipsRewrite()
    {
        // 既有文件用 PascalCase 且单行（与待写格式不同）——语义相同就不该重写
        string target = Path.Combine(_appDir, InstallerConstants.DataLocationsFileName);
        const string existing = "{\"HistoryDatabaseDirectory\":\"D:\\\\db\\\\\",\"saveFilePath\":\"D:\\\\save\"}";
        File.WriteAllText(target, existing);

        var lines = new List<string>();
        InstallerLogger logger = CreateLogger(lines);
        InstallContext ctx = CreateContext(logger, historyDb: @"D:\db", savePath: @"D:\save");

        new WriteDataLocationsJsonStep().Execute(ctx, DataLocationsStep());

        Assert.Contains(lines, l => l.Contains("跳过写入", StringComparison.Ordinal));
        Assert.Equal(existing, File.ReadAllText(target));
    }

    [Fact]
    public void WriteDataLocationsJson_ChangedSavePath_RewritesCamelCase()
    {
        string target = Path.Combine(_appDir, InstallerConstants.DataLocationsFileName);
        File.WriteAllText(target, "{\"historyDatabaseDirectory\":\"D:\\\\db\",\"saveFilePath\":\"D:\\\\old\"}");

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger, historyDb: @"D:\db", savePath: @"D:\new");

        new WriteDataLocationsJsonStep().Execute(ctx, DataLocationsStep());

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(target));
        Assert.Equal("D:\\db", doc.RootElement.GetProperty("historyDatabaseDirectory").GetString());
        Assert.Equal("D:\\new", doc.RootElement.GetProperty("saveFilePath").GetString());
    }

    [Fact]
    public void WriteVersionBranchJson_SameSets_SkipsRewrite_EvenIfDisplayNameChanged()
    {
        string target = Path.Combine(_appDir, InstallerConstants.VersionBranchFileName);
        const string existing = """
            {
              "currentBranch": "torque",
              "currentBranchDisplayName": "旧展示名",
              "enabledModuleIds": [ "TorqueTest" ],
              "enabledHardwareIds": [ "C2A4", "FY072" ]
            }
            """;
        File.WriteAllText(target, existing);

        var lines = new List<string>();
        InstallerLogger logger = CreateLogger(lines);
        InstallContext ctx = CreateContext(logger,
            branch: new BranchSelection("torque", "扭力", ["TorqueTest"], ["FY072", "C2A4"], "扭矩虚位测试"));

        new WriteVersionBranchJsonStep().Execute(ctx, VersionBranchStep());

        Assert.Contains(lines, l => l.Contains("跳过写入", StringComparison.Ordinal));
        Assert.Equal(existing, File.ReadAllText(target));
    }

    [Fact]
    public void WriteVersionBranchJson_ChangedModuleSet_Rewrites()
    {
        string target = Path.Combine(_appDir, InstallerConstants.VersionBranchFileName);
        File.WriteAllText(target, """
            { "currentBranch": "torque", "currentBranchDisplayName": "扭力",
              "enabledModuleIds": [ "TorqueTest" ], "enabledHardwareIds": [] }
            """);

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger,
            branch: new BranchSelection("hipot", "绝缘耐压", ["HipotTest"], ["TH9110"], "绝缘耐压测试"));

        new WriteVersionBranchJsonStep().Execute(ctx, VersionBranchStep());

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(target));
        Assert.Equal("hipot", doc.RootElement.GetProperty("currentBranch").GetString());
        Assert.Equal(new[] { "HipotTest" },
            doc.RootElement.GetProperty("enabledModuleIds").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    // ===== 2) 换家族重装：清旧分支文件但保留 Data =====

    [Fact]
    public void CopyFiles_BranchChanged_RemovesStaleFiles_KeepsUserData()
    {
        // 旧分支（full）装过 Hipot 专属 DLL；新装 torque 载荷里没有它
        WriteFile(Path.Combine(_appDir, "AppFramework.Module.HipotTest.UI.dll"), "stale-hipot");
        WriteFile(Path.Combine(_appDir, "AppFramework.exe"), "old-app");
        WriteInstalledManifest("full",
            "AppFramework.exe",
            "AppFramework.Module.HipotTest.UI.dll",
            @"Data\Database\AppDataBase.db"); // 防御：即使清单误含数据文件也不得删

        // 用户数据
        WriteFile(Path.Combine(_appDir, "Data", "Database", "AppDataBase.db"), "user-db");
        WriteFile(Path.Combine(_appDir, "Data", "Profiles", "a.json"), "profile");
        WriteFile(Path.Combine(_appDir, "Data", "Logs", "x.txt"), "log");

        // 新载荷（torque）
        WriteFile(Path.Combine(_payloadDir, "AppFramework.exe"), "new-app");
        WriteFile(Path.Combine(_payloadDir, "AppFramework.Module.TorqueTest.UI.dll"), "torque");

        var lines = new List<string>();
        InstallerLogger logger = CreateLogger(lines);
        InstallContext ctx = CreateContext(logger, branch: new BranchSelection("torque", "扭力", ["TorqueTest"], [], "扭矩虚位测试"));

        new CopyFilesStep().Execute(ctx, CopyFilesStepDef());

        Assert.False(File.Exists(Path.Combine(_appDir, "AppFramework.Module.HipotTest.UI.dll")));
        Assert.Equal("new-app", File.ReadAllText(Path.Combine(_appDir, "AppFramework.exe")));
        Assert.True(File.Exists(Path.Combine(_appDir, "AppFramework.Module.TorqueTest.UI.dll")));

        // 用户数据一字不动
        Assert.Equal("user-db", File.ReadAllText(Path.Combine(_appDir, "Data", "Database", "AppDataBase.db")));
        Assert.Equal("profile", File.ReadAllText(Path.Combine(_appDir, "Data", "Profiles", "a.json")));
        Assert.Equal("log", File.ReadAllText(Path.Combine(_appDir, "Data", "Logs", "x.txt")));

        Assert.Contains(lines, l => l.Contains("安装分支变更（full → torque）", StringComparison.Ordinal));
    }

    [Fact]
    public void CopyFiles_SameBranch_KeepsStaleFiles()
    {
        WriteFile(Path.Combine(_appDir, "Legacy.Only.dll"), "legacy");
        WriteInstalledManifest("torque", "Legacy.Only.dll");
        WriteFile(Path.Combine(_payloadDir, "AppFramework.exe"), "new-app");

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger, branch: new BranchSelection("torque", "扭力", ["TorqueTest"], [], "扭矩虚位测试"));

        new CopyFilesStep().Execute(ctx, CopyFilesStepDef());

        // 同分支升级只覆盖、不删（Legacy.Only.dll 不在新载荷内也应保留）
        Assert.True(File.Exists(Path.Combine(_appDir, "Legacy.Only.dll")));
        Assert.True(File.Exists(Path.Combine(_appDir, "AppFramework.exe")));
    }

    [Fact]
    public void CopyFiles_LegacyManifestWithoutBranch_KeepsEverything()
    {
        WriteFile(Path.Combine(_appDir, "Legacy.Only.dll"), "legacy");
        // 旧版本安装器写的清单：没有 branch 字段
        File.WriteAllText(Path.Combine(_appDir, InstallerConstants.InstalledManifestFileName),
            """{ "version": "1.0.0", "components": [ "app" ], "files": [ "Legacy.Only.dll" ] }""");
        WriteFile(Path.Combine(_payloadDir, "AppFramework.exe"), "new-app");

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger, branch: new BranchSelection("torque", "扭力", ["TorqueTest"], [], "扭矩虚位测试"));

        new CopyFilesStep().Execute(ctx, CopyFilesStepDef());

        Assert.True(File.Exists(Path.Combine(_appDir, "Legacy.Only.dll")));
    }

    // ===== 3) 卸载保留策略 =====

    [Fact]
    public void Uninstall_KeepUserData_RetainsDataAndConfig()
    {
        WriteFile(Path.Combine(_appDir, "Data", "Database", "AppDataBase.db"), "user-db");
        WriteFile(Path.Combine(_localRoot, "Config", "softwareSettings.json"), "{}");
        WriteFile(Path.Combine(_appDir, InstallerConstants.DataLocationsFileName), "{}");
        WriteFile(Path.Combine(_appDir, InstallerConstants.VersionBranchFileName), "{}");

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger, keepUserData: true);

        UninstallEngine.ApplyUserDataPolicy(ctx, _appDir, _localRoot);

        Assert.True(File.Exists(Path.Combine(_appDir, "Data", "Database", "AppDataBase.db")));
        Assert.True(File.Exists(Path.Combine(_localRoot, "Config", "softwareSettings.json")));
        Assert.True(File.Exists(Path.Combine(_appDir, InstallerConstants.DataLocationsFileName)));
        Assert.True(File.Exists(Path.Combine(_appDir, InstallerConstants.VersionBranchFileName)));
    }

    [Fact]
    public void Uninstall_RemoveUserData_DeletesDataAndConfig_KeepsSystemLibrary()
    {
        WriteFile(Path.Combine(_appDir, "Data", "Database", "AppDataBase.db"), "user-db");
        WriteFile(Path.Combine(_appDir, "Data", "Logs", "x.txt"), "log");
        WriteFile(Path.Combine(_localRoot, "Config", "softwareSettings.json"), "{}");
        WriteFile(Path.Combine(_appDir, InstallerConstants.DataLocationsFileName), "{}");
        WriteFile(Path.Combine(_appDir, InstallerConstants.VersionBranchFileName), "{}");
        WriteFile(Path.Combine(_systemRoot, "AppSystem.db"), "accounts");

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger, keepUserData: false);

        UninstallEngine.ApplyUserDataPolicy(ctx, _appDir, _localRoot);

        Assert.False(Directory.Exists(Path.Combine(_appDir, "Data")));
        Assert.False(Directory.Exists(_localRoot));
        Assert.False(File.Exists(Path.Combine(_appDir, InstallerConstants.DataLocationsFileName)));
        Assert.False(File.Exists(Path.Combine(_appDir, InstallerConstants.VersionBranchFileName)));

        // 系统库（账号/角色）永不随卸载删除
        Assert.Equal("accounts", File.ReadAllText(Path.Combine(_systemRoot, "AppSystem.db")));
    }

    [Fact]
    public void Uninstall_RemoveUserData_DeletesOnlyCurrentBranchConfig_KeepsSiblingBranches()
    {
        string hipotRoot = Path.Combine(_root, "local", "hipot");
        string torqueRoot = Path.Combine(_root, "local", "torque");
        WriteFile(Path.Combine(hipotRoot, "Config", "hardwareSettings.json"), "{}");
        WriteFile(Path.Combine(torqueRoot, "Config", "hardwareSettings.json"), "{}");
        // 旧版固定目录（TestFramework）可能仍被旧版本/其它分支使用，卸载分支不得顺手删
        WriteFile(Path.Combine(_localRoot, "Config", "softwareSettings.json"), "{}");
        WriteFile(Path.Combine(_appDir, "Data", "Database", "AppDataBase.db"), "user-db");

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger, keepUserData: false);

        // 只删本分支（hipot）的每用户配置
        UninstallEngine.ApplyUserDataPolicyAt(ctx, _appDir, hipotRoot);

        Assert.False(Directory.Exists(hipotRoot));
        Assert.True(File.Exists(Path.Combine(torqueRoot, "Config", "hardwareSettings.json")));
        Assert.True(File.Exists(Path.Combine(_localRoot, "Config", "softwareSettings.json")));
        Assert.False(Directory.Exists(Path.Combine(_appDir, "Data")));
    }

    [Fact]
    public void Uninstall_DeleteRuntimeTempArtifacts_RemovesTempAndLegacyCaches_KeepsData()
    {
        WriteFile(Path.Combine(_appDir, "Temp", "ApiCache", "api.bin"), "cache");
        WriteFile(Path.Combine(_appDir, "Temp", "UpdateDownloads", "setup.exe"), "pkg");
        WriteFile(Path.Combine(_appDir, "Data", "Resources", "Avatar", "a.png"), "avatar");
        WriteFile(Path.Combine(_appDir, "PythonScripts", "old.py"), "old");
        WriteFile(Path.Combine(_appDir, "ApiCache", "x.bin"), "x");

        UninstallEngine.DeleteRuntimeTempArtifacts(CreateContext(CreateLogger()), _appDir);

        // 临时目录与旧版根缓存/脚本属临时/程序内容，无论是否保留数据都清
        Assert.False(Directory.Exists(Path.Combine(_appDir, "Temp")));
        Assert.False(Directory.Exists(Path.Combine(_appDir, "PythonScripts")));
        Assert.False(Directory.Exists(Path.Combine(_appDir, "ApiCache")));
        // Data 下的头像属于用户数据，不得被临时清理顺手删掉
        Assert.Equal("avatar", File.ReadAllText(Path.Combine(_appDir, "Data", "Resources", "Avatar", "a.png")));
    }

    [Fact]
    public void TryDeleteEmptyDir_NonEmptyInstallDir_IsKept()
    {
        WriteFile(Path.Combine(_appDir, "Data", "Profiles", "a.json"), "profile");

        InstallerLogger logger = CreateLogger();
        InstallContext ctx = CreateContext(logger);

        UninstallEngine.TryDeleteEmptyDir(ctx, _appDir);

        // 回归：曾用递归删除导致「卸载 keep=true 也删掉 {app}\Data」
        Assert.True(Directory.Exists(_appDir));
        Assert.True(File.Exists(Path.Combine(_appDir, "Data", "Profiles", "a.json")));
    }

    // ===== 辅助 =====

    private InstallerLogger CreateLogger(List<string>? lines = null)
    {
        var logger = new InstallerLogger();
        if (lines is not null) logger.LineLogged += lines.Add;
        return logger;
    }

    private InstallContext CreateContext(
        InstallerLogger logger,
        string? historyDb = null,
        string? savePath = null,
        BranchSelection? branch = null,
        bool keepUserData = true) => new()
        {
            Manifest = new InstallManifest(),
            Logger = logger,
            Options = CommandLineOptions.Parse([]),
            InstallDirectory = _appDir,
            SourceDirectory = _root,
            WorkDirectory = _root,
            Version = "1.0.0",
            SetupExePath = Path.Combine(_root, "AppFramework-Setup.exe"),
            UninstallCopyPath = Path.Combine(_appDir, "Uninstall", "Uninstall.exe"),
            HistoryDatabaseDirectory = historyDb,
            SaveFilePath = savePath,
            BranchSelection = branch,
            KeepUserData = keepUserData,
        };

    private static StepDef DataLocationsStep() => new()
    {
        Id = "write_data_locations",
        Type = "WriteDataLocationsJson",
        Target = "{app}\\DataLocations.json",
        DisplayName = "正在写入数据位置配置…",
    };

    private static StepDef VersionBranchStep() => new()
    {
        Id = "write_version_branch",
        Type = "WriteVersionBranchJson",
        Target = "{app}\\VersionBranch.json",
        DisplayName = "正在写入版本分支配置…",
    };

    private StepDef CopyFilesStepDef() => new()
    {
        Id = "copy_app",
        Type = "CopyFiles",
        Component = "app",
        Source = _payloadDir,
        Target = "{app}",
        DisplayName = "正在复制应用文件…",
    };

    private void WriteInstalledManifest(string branch, params string[] files)
    {
        var doc = new
        {
            version = "1.0.0.1",
            branch,
            components = new[] { "app" },
            files,
        };
        File.WriteAllText(Path.Combine(_appDir, InstallerConstants.InstalledManifestFileName),
            JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void WriteFile(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
    }
}
