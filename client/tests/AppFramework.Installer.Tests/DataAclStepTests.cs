using System.Security.AccessControl;
using System.Security.Principal;
using AppFramework.Installer.Engine;
using AppFramework.Installer.Engine.Steps;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Tests;

/// <summary>
/// B3（Program Files 写权限）：GrantDirectoryWrite 步骤回归。
/// 锁三件事：①类型契约与默认目标；②执行时按统一布局预建 <c>{app}\Data</c> 子目录
/// （Database/History/Payload/Profiles/Logs/Resources/PythonScripts，与客户端 AppPathPlaceholder 一致）
/// 并建出 <c>{app}\Temp</c>；③已存在的用户数据不被清空（授权不是重建目录）。
/// 授权规则本身尽力断言：非 NTFS 或权限受限环境下 GetAccessControl 会抛，此时只验证步骤不中断安装
/// （生产语义同样是「失败仅告警」），避免测试机差异导致误红。
/// </summary>
public sealed class DataAclStepTests : IDisposable
{
    private static readonly string[] ExpectedSubDirectories =
    [
        InstallerConstants.DatabaseDirName,
        InstallerConstants.HistoryDirName,
        InstallerConstants.PayloadDirName,
        InstallerConstants.ProfilesDirName,
        InstallerConstants.LogsDirName,
        InstallerConstants.ResourcesDirName,
        InstallerConstants.PythonScriptsDirName,
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "appfw-acl", Guid.NewGuid().ToString("N"));
    private readonly string _appDir;

    public DataAclStepTests()
    {
        _appDir = Path.Combine(_root, "app");
        Directory.CreateDirectory(_appDir);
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
    public void HandlesType_IsGrantDirectoryWrite()
    {
        Assert.Equal("GrantDirectoryWrite", new GrantDirectoryWriteStep().HandlesType);
    }

    [Fact]
    public void Execute_CreatesDataLayoutSubDirectoriesAndTempRoot()
    {
        new GrantDirectoryWriteStep().Execute(CreateContext(), AclStep());

        foreach (string sub in ExpectedSubDirectories)
        {
            Assert.True(Directory.Exists(Path.Combine(_appDir, "Data", sub)),
                $"缺少子目录：Data\\{sub}（首启前必须建好，避免 Program Files 无写权限时首启失败）");
        }

        Assert.True(Directory.Exists(Path.Combine(_appDir, "Temp")),
            "缺少 {app}\\Temp：缓存/更新下载/备份暂存都写这里，必须安装期创建并授权");
    }

    [Fact]
    public void Execute_ExistingUserData_IsPreserved()
    {
        // 升级/修复时 Data 下已有库、档案、日志：授权步骤不得清空/重建它们
        string dbFile = Path.Combine(_appDir, "Data", "Database", "AppDataBase.db");
        WriteFile(dbFile, "history-db");
        WriteFile(Path.Combine(_appDir, "Data", "Profiles", "a.json"), "profile");

        new GrantDirectoryWriteStep().Execute(CreateContext(), AclStep());

        Assert.Equal("history-db", File.ReadAllText(dbFile));
        Assert.Equal("profile", File.ReadAllText(Path.Combine(_appDir, "Data", "Profiles", "a.json")));
    }

    [Fact]
    public void Execute_WithoutTargets_FallsBackToAppDataAndTemp()
    {
        // 清单未写 targets 时的默认目标：{app}\Data 与 {app}\Temp（与客户端统一布局一致）
        StepDef step = new() { Id = "grant_data_acl", Type = "GrantDirectoryWrite", DisplayName = "正在配置文件目录权限…" };

        new GrantDirectoryWriteStep().Execute(CreateContext(), step);

        Assert.True(Directory.Exists(Path.Combine(_appDir, "Data", "Database")));
        Assert.True(Directory.Exists(Path.Combine(_appDir, "Temp")));
    }

    [Fact]
    public void Execute_GrantsBuiltinUsersModify()
    {
        new GrantDirectoryWriteStep().Execute(CreateContext(), AclStep());

        DirectorySecurity security;
        try
        {
            security = new DirectoryInfo(Path.Combine(_appDir, "Data")).GetAccessControl();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException)
        {
            // 非 NTFS/权限受限：安装器只告警不中断，此处同样不判定
            return;
        }

        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        Assert.Contains(
            security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>(),
            rule => rule.AccessControlType == AccessControlType.Allow
                    && rule.IdentityReference is SecurityIdentifier sid && users.Equals(sid)
                    && (rule.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify);
    }

    // ===== 辅助 =====

    private InstallContext CreateContext() => new()
    {
        Manifest = new InstallManifest(),
        Logger = new InstallerLogger(),
        Options = CommandLineOptions.Parse([]),
        InstallDirectory = _appDir,
        SourceDirectory = _root,
        WorkDirectory = _root,
        Version = "1.0.0",
        SetupExePath = Path.Combine(_root, "AppFramework-Setup.exe"),
        UninstallCopyPath = Path.Combine(_appDir, "Uninstall", "Uninstall.exe"),
    };

    private static StepDef AclStep() => new()
    {
        Id = "grant_data_acl",
        Type = "GrantDirectoryWrite",
        Component = "app",
        DisplayName = "正在配置文件目录权限…",
        Targets = ["{app}\\Data", "{app}\\Temp"],
    };

    private static void WriteFile(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
    }
}
