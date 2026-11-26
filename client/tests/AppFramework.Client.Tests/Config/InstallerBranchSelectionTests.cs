using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Utils;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// ST-18 / 需求3：安装期版本分支侧载（InstallerBranchSelection）行为验证。
/// 契约：读 {app}\VersionBranch.json 把安装时选定的测试家族写进 VersionBranchSettings，
/// 并以侧载内容 SHA256（"Installer"/"BranchSelectionHash"）作幂等口径：内容未变→跳过（重启/重装同分支不重复写），
/// 内容变化（重装另一 family）→重新应用（应用内已无分支切换，侧载是分支唯一来源）；
/// 空集合 = 不裁剪（全加载）；分支名缺失/坏 JSON 不应用也不记 hash，绝不阻断启动。
///
/// 手法（镜像 ConfigManagerFacadeBehaviorTests）：以「目录隔离的真实 ConfigManager」作配置探针；
/// sidecar 固定读 AppContext.BaseDirectory（AppPathPlaceholder.AppRootDirectory），
/// 本类用例在测试落地目录临时放置/清理 VersionBranch.json（该文件名仅本类使用，类内 xUnit 串行）。
/// </summary>
public sealed class InstallerBranchSelectionTests : IDisposable
{
    private const string MarkerSection = "Installer";
    private const string BranchSelectionHashKey = "BranchSelectionHash";

    private readonly string _configDir =
        Path.Combine(Path.GetTempPath(), "appfw-branch-sidecar", Guid.NewGuid().ToString("N"));

    private readonly string _sidecarPath =
        Path.Combine(AppPathPlaceholder.AppRootDirectory, InstallerBranchSelection.VersionBranchFileName);

    private readonly ConfigManager _config;

    public InstallerBranchSelectionTests()
    {
        Directory.CreateDirectory(_configDir);
        _config = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _configDir,
            EnableFileWatcher = false,
        });

        // 每用例从干净状态出发：清掉可能残留的 sidecar（仅在上一条用例异常中断时才有）
        TryDeleteSidecar();
    }

    public void Dispose()
    {
        _config.Dispose();
        TryDeleteSidecar();

        try
        {
            if (Directory.Exists(_configDir))
            {
                Directory.Delete(_configDir, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理尽力而为，不影响用例结论
        }
    }

    // ===== sidecar 缺失：不动配置、不记 hash =====

    [Fact]
    public void ApplyOnce_SidecarMissing_LeavesSettingsUntouched()
    {
        InstallerBranchSelection.ApplyOnce(_config);

        Assert.Equal(VersionBranchSettings.DefaultBranchName, _config.Get<VersionBranchSettings>().CurrentBranch);
        Assert.False(IsHashRecorded());
    }

    // ===== hipot 家族：种入分支与启用集合、记 hash =====

    [Fact]
    public void ApplyOnce_HipotFamily_SeedsBranchAndCollections()
    {
        WriteSidecar("""
            {
              "currentBranch": "hipot",
              "currentBranchDisplayName": "绝缘耐压",
              "enabledModuleIds": [ "HipotTest" ],
              "enabledHardwareIds": [ "TH9110", "ScanUsb" ]
            }
            """);

        InstallerBranchSelection.ApplyOnce(_config);

        VersionBranchSettings settings = _config.Get<VersionBranchSettings>();
        Assert.Equal("hipot", settings.CurrentBranch);
        Assert.Equal("绝缘耐压", settings.CurrentBranchDisplayName);
        Assert.Equal(new[] { "HipotTest" }, settings.EnabledModuleIds);
        Assert.Equal(new[] { "TH9110", "ScanUsb" }, settings.EnabledHardwareIds);
        Assert.True(settings.HasModuleFilter);
        Assert.True(settings.HasHardwareFilter);
        Assert.True(IsHashRecorded());
    }

    // ===== full 家族：空集合 = 全加载语义 =====

    [Fact]
    public void ApplyOnce_FullFamily_EmptyCollections_MeansLoadAll()
    {
        WriteSidecar("""
            {
              "currentBranch": "full",
              "currentBranchDisplayName": "全功能",
              "enabledModuleIds": [],
              "enabledHardwareIds": []
            }
            """);

        InstallerBranchSelection.ApplyOnce(_config);

        VersionBranchSettings settings = _config.Get<VersionBranchSettings>();
        Assert.Equal("full", settings.CurrentBranch);
        Assert.False(settings.HasModuleFilter);
        Assert.False(settings.HasHardwareFilter);
        Assert.True(IsHashRecorded());
    }

    // ===== 幂等：侧载内容未变（重启 / 重装同分支）→ 不重复覆盖配置 =====

    [Fact]
    public void ApplyOnce_SameSidecarContent_DoesNotReapply()
    {
        WriteSidecar("""
            {
              "currentBranch": "hipot",
              "currentBranchDisplayName": "绝缘耐压",
              "enabledModuleIds": [ "HipotTest" ],
              "enabledHardwareIds": [ "TH9110" ]
            }
            """);
        InstallerBranchSelection.ApplyOnce(_config);

        // 模拟配置被后续修改（运维恢复配置文件等）：侧载内容未变 → 不重新应用
        VersionBranchSettings settings = _config.Get<VersionBranchSettings>();
        settings.CurrentBranch = "torque";
        settings.CurrentBranchDisplayName = "扭矩·虚位";
        settings.EnabledModuleIds = new[] { "TorqueTest", "VirtualPosition" };
        _config.Set(settings);

        InstallerBranchSelection.ApplyOnce(_config);

        settings = _config.Get<VersionBranchSettings>();
        Assert.Equal("torque", settings.CurrentBranch);
        Assert.Equal(new[] { "TorqueTest", "VirtualPosition" }, settings.EnabledModuleIds);
    }

    // ===== 可重入：重装另一 family 覆盖侧载 → 重新应用新分支 =====

    [Fact]
    public void ApplyOnce_SidecarContentChanged_ReappliesNewBranch()
    {
        WriteSidecar("""
            {
              "currentBranch": "hipot",
              "currentBranchDisplayName": "绝缘耐压",
              "enabledModuleIds": [ "HipotTest" ],
              "enabledHardwareIds": [ "TH9110" ]
            }
            """);
        InstallerBranchSelection.ApplyOnce(_config);
        Assert.Equal("hipot", _config.Get<VersionBranchSettings>().CurrentBranch);

        // 用 torque 安装包重装：安装器覆盖侧载 → hash 变化 → 重新应用
        WriteSidecar("""
            {
              "currentBranch": "torque",
              "currentBranchDisplayName": "扭矩·虚位",
              "enabledModuleIds": [ "TorqueTest", "VirtualPosition" ],
              "enabledHardwareIds": [ "C2A4", "FY072", "Modbus" ]
            }
            """);
        InstallerBranchSelection.ApplyOnce(_config);

        VersionBranchSettings settings = _config.Get<VersionBranchSettings>();
        Assert.Equal("torque", settings.CurrentBranch);
        Assert.Equal("扭矩·虚位", settings.CurrentBranchDisplayName);
        Assert.Equal(new[] { "TorqueTest", "VirtualPosition" }, settings.EnabledModuleIds);
        Assert.Equal(new[] { "C2A4", "FY072", "Modbus" }, settings.EnabledHardwareIds);
    }

    // ===== 未指定分支：不应用也不记 hash（后续侧载更新仍可生效） =====

    [Fact]
    public void ApplyOnce_BlankBranch_DoesNotApplyNorMark()
    {
        WriteSidecar("""{ "currentBranch": "" }""");
        InstallerBranchSelection.ApplyOnce(_config);

        Assert.Equal(VersionBranchSettings.DefaultBranchName, _config.Get<VersionBranchSettings>().CurrentBranch);
        Assert.False(IsHashRecorded());

        // 未记 hash 的直接证据：换成合法 sidecar 再应用一次即生效
        WriteSidecar("""
            {
              "currentBranch": "hipot",
              "currentBranchDisplayName": "绝缘耐压",
              "enabledModuleIds": [ "HipotTest" ],
              "enabledHardwareIds": [ "TH9110" ]
            }
            """);
        InstallerBranchSelection.ApplyOnce(_config);

        Assert.Equal("hipot", _config.Get<VersionBranchSettings>().CurrentBranch);
        Assert.True(IsHashRecorded());
    }

    // ===== 坏 JSON：吞掉异常、不记 hash（下次启动仍会尝试） =====

    [Fact]
    public void ApplyOnce_BrokenJson_SwallowedAndUnmarked()
    {
        WriteSidecar("{ broken json");

        Exception? ex = Record.Exception(() => InstallerBranchSelection.ApplyOnce(_config));

        Assert.Null(ex);
        Assert.Equal(VersionBranchSettings.DefaultBranchName, _config.Get<VersionBranchSettings>().CurrentBranch);
        Assert.False(IsHashRecorded());
    }

    // ===== 缺省显示名回落为分支名 =====

    [Fact]
    public void ApplyOnce_MissingDisplayName_FallsBackToBranchName()
    {
        WriteSidecar("""
            { "currentBranch": "hipot", "enabledModuleIds": [ "HipotTest" ], "enabledHardwareIds": [ "TH9110" ] }
            """);

        InstallerBranchSelection.ApplyOnce(_config);

        Assert.Equal("hipot", _config.Get<VersionBranchSettings>().CurrentBranchDisplayName);
    }

    // ===== 辅助 =====

    private bool IsHashRecorded() =>
        _config.GetValue(MarkerSection, BranchSelectionHashKey) is string hash && hash.Length > 0;

    private void WriteSidecar(string json) => File.WriteAllText(_sidecarPath, json);

    private void TryDeleteSidecar()
    {
        try
        {
            if (File.Exists(_sidecarPath))
            {
                File.Delete(_sidecarPath);
            }
        }
        catch
        {
            // 清理尽力而为（残留会被下一用例的构造器再次清理）
        }
    }
}
