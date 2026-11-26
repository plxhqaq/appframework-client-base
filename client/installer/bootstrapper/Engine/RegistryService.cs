using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 程序和功能（ARP）注册表读写。对齐 .iss：走 HKLM64 视图，键后缀用同一 AppId GUID，
/// 字段映射 DisplayIcon/UninstallString/ModifyPath 等，控制面板「更改/卸载」据此路由回本 exe。
/// <para>
/// 产品共存（配置/安装隔离）：每个产品身份键（productKey = <c>{family}</c> 或 <c>{family}-lic</c>，
/// 方案 §15）一条登记 <c>AppFramework_{AppIdRaw}_{productKey}</c>。
/// 若共用固定键，后装的会覆盖前一个的卸载入口、安装位置与组件集合，卸载时只能卸掉最后一个。
/// 旧版固定键（无后缀）仅作升级兼容：读时按安装目录下 installed-manifest.json 的 productKey 匹配；
/// 写/删新键时若旧键指向同一安装目录则一并清理，避免 ARP 出现重复条目。
/// </para>
/// </summary>
public sealed class RegistryService
{
    private readonly string _appDirectory;
    private readonly string _version;

    public RegistryService(string appDirectory, string version)
    {
        _appDirectory = appDirectory;
        _version = version;
    }

    /// <summary>写入/更新本产品的 ARP 卸载登记（安装完成时调用）。</summary>
    /// <param name="setupExePath">引导器 exe 绝对路径（UninstallString/ModifyPath 用它带 /UNINSTALL /REPAIR）。</param>
    /// <param name="uninstallCopyPath">安装时拷入 {app}\Uninstall 的 exe 副本路径；UninstallString 指向它使卸载不依赖介质。</param>
    /// <param name="components">已装组件集合（逗号分隔），供升级继承。</param>
    /// <param name="installSource">媒体/安装源目录（修复时定位素材）。</param>
    /// <param name="productKey">本产品身份键（<c>{family}</c> 或 <c>{family}-lic</c>，决定登记键后缀）。</param>
    /// <param name="productName">对外产品名（决定 DisplayName 显示文本；带授权变体已含「（授权版）」）。</param>
    public void WriteUninstallEntry(string setupExePath, string uninstallCopyPath, string components,
        string? installSource, string? productKey, string productName)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey key = baseKey.CreateSubKey(BranchPaths.UninstallKeyPathFor(productKey), writable: true);

        string exe = Path.Combine(_appDirectory, InstallerConstants.AppExeName);
        long sizeMb = EstimateSizeMb(_appDirectory);

        // 显示名为中文产品名：控制面板/设置里不再出现 AppFramework 框架名
        // （同机多产品靠产品名区分，带授权变体已含「（授权版）」）。
        // 升级/修复/卸载识别均按登记键与 installed-manifest 判定，不依赖本文本。
        key.SetValue("DisplayName", BranchPaths.DisplayNameFor(productName, _version));
        key.SetValue("DisplayVersion", _version);
        key.SetValue("Publisher", InstallerConstants.AppPublisher);
        key.SetValue("DisplayIcon", exe);
        key.SetValue("InstallLocation", _appDirectory);
        key.SetValue("InstallSource", installSource ?? Path.GetDirectoryName(setupExePath) ?? string.Empty);
        key.SetValue("EstimatedSize", (int)(sizeMb * 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 0, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
        key.SetValue("WindowsInstaller", 0, RegistryValueKind.DWord);

        // 副本缺失时退回原 exe 路径（尽量保证卸载入口可用）
        string uninstallExe = File.Exists(uninstallCopyPath) ? uninstallCopyPath : setupExePath;
        // 本 exe 为安装/卸载/修复合一，必须以 /UNINSTALL 区分动词：
        //   UninstallString（交互卸载）带 /UNINSTALL；
        //   QuietUninstallString（静默卸载）额外带 /VERYSILENT /SUPPRESSMSGBOXES 使其命中无 UI 分支（缺 /UNINSTALL 会误装）。
        key.SetValue("UninstallString", Quote(uninstallExe) + " /UNINSTALL", RegistryValueKind.String);
        key.SetValue("QuietUninstallString", Quote(uninstallExe) + " /UNINSTALL /VERYSILENT /SUPPRESSMSGBOXES /NORESTART", RegistryValueKind.String);
        // 修复走安装副本（内嵌载荷已含应用主体，不依赖原始介质）；交互向导，不带静默标志。
        key.SetValue("ModifyPath", Quote(uninstallExe) + " /REPAIR", RegistryValueKind.String);

        // 组件集合登记（等价 Inno 依同 AppId 继承组件）
        key.SetValue("InstalledComponents", components, RegistryValueKind.String);

        // 旧版固定键若指向同一安装目录（从旧版升级）→ 删除，避免 ARP 保留一条失效的重复登记
        TryDeleteLegacyEntryForSameLocation(baseKey);
    }

    /// <summary>
    /// 查找本产品实际生效的 ARP 键路径：优先新键；否则旧版固定键且其安装目录记录的 productKey 与本产品一致
    /// （旧清单元该字段的早期版本按同产品兼容处理）。找不到返回 null。
    /// </summary>
    public static string? FindInstalledKeyPath(string? productKey)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

        string newKeyPath = BranchPaths.UninstallKeyPathFor(productKey);
        using (RegistryKey? newKey = baseKey.OpenSubKey(newKeyPath))
        {
            if (newKey is not null) return newKeyPath;
        }

        return LegacyKeyMatchesBranch(baseKey, productKey) ? InstallerConstants.UninstallKeyPath : null;
    }

    /// <summary>不区分分支，查任一已装登记（卸载/修复向导的入口防护用）。</summary>
    public static string? FindAnyInstalledKeyPath()
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

        using (RegistryKey? legacy = baseKey.OpenSubKey(InstallerConstants.UninstallKeyPath))
        {
            if (legacy is not null) return InstallerConstants.UninstallKeyPath;
        }

        string prefix = LegacyKeyNamePrefix;
        try
        {
            using RegistryKey? root = baseKey.OpenSubKey(InstallerConstants.UninstallRootKey);
            if (root is not null)
            {
                foreach (string name in root.GetSubKeyNames())
                {
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return InstallerConstants.UninstallRootKey + "\\" + name;
                    }
                }
            }
        }
        catch (Exception)
        {
            // 注册表读取受限：按未安装处理，由向导提示
        }

        return null;
    }

    /// <summary>读回指定产品上次已装组件（升级未显式 /COMPONENTS= 时继承；跳变体不继承）。</summary>
    public static string? ReadInstalledComponents(string? productKey)
    {
        string? keyPath = FindInstalledKeyPath(productKey);
        if (keyPath is null) return null;

        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = baseKey.OpenSubKey(keyPath);
        return key?.GetValue("InstalledComponents") as string;
    }

    /// <summary>指定产品是否已由本安装器登记。</summary>
    public static bool IsRegistered(string? productKey) => FindInstalledKeyPath(productKey) is not null;

    /// <summary>读指定 ARP 键的 InstallLocation（键不存在返回 null）。</summary>
    public static string? ReadInstallLocation(string keyPath)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = baseKey.OpenSubKey(keyPath);
        return key?.GetValue("InstallLocation") as string;
    }

    /// <summary>读指定 ARP 键对应安装目录下 installed-manifest.json 记录的分支（读不到返回 null）。</summary>
    public static string? ReadRegisteredBranch(string keyPath)
    {
        string? location = ReadInstallLocation(keyPath);
        return string.IsNullOrWhiteSpace(location) ? null : ReadRecordedBranch(location!);
    }

    /// <summary>删除本产品的 ARP 登记；旧版固定键若指向同一安装目录也一并删除（升级迁移后的收尾）。</summary>
    public static void RemoveUninstallEntry(string? productKey, string appDir)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        try
        {
            baseKey.DeleteSubKeyTree(BranchPaths.UninstallKeyPathFor(productKey), throwOnMissingSubKey: false);
        }
        catch (Exception)
        {
            // 删除失败交由卸载器记日志，不抛
        }

        try
        {
            bool sameLocation = false;
            using (RegistryKey? legacy = baseKey.OpenSubKey(InstallerConstants.UninstallKeyPath))
            {
                sameLocation = legacy is not null && PathsEqual(legacy.GetValue("InstallLocation") as string, appDir);
            }

            if (sameLocation)
            {
                baseKey.DeleteSubKeyTree(InstallerConstants.UninstallKeyPath, throwOnMissingSubKey: false);
            }
        }
        catch (Exception)
        {
            // 同上：旧键清理属尽力而为
        }
    }

    private const string LegacyKeyNamePrefix = "AppFramework_" + InstallerConstants.AppIdRaw + "_";

    private static bool LegacyKeyMatchesBranch(RegistryKey baseKey, string? productKey)
    {
        using RegistryKey? legacy = baseKey.OpenSubKey(InstallerConstants.UninstallKeyPath);
        if (legacy is null) return false;

        string? location = legacy.GetValue("InstallLocation") as string;
        if (string.IsNullOrWhiteSpace(location)) return true; // 早期登记缺 InstallLocation：保守视为同产品

        string? recorded = ReadRecordedBranch(location!);
        return string.IsNullOrWhiteSpace(recorded)
            || string.Equals(BranchPaths.Normalize(recorded), BranchPaths.Normalize(productKey), StringComparison.OrdinalIgnoreCase);
    }

    private void TryDeleteLegacyEntryForSameLocation(RegistryKey baseKey)
    {
        try
        {
            bool sameLocation = false;
            using (RegistryKey? legacy = baseKey.OpenSubKey(InstallerConstants.UninstallKeyPath))
            {
                sameLocation = legacy is not null && PathsEqual(legacy.GetValue("InstallLocation") as string, _appDirectory);
            }

            if (sameLocation)
            {
                baseKey.DeleteSubKeyTree(InstallerConstants.UninstallKeyPath, throwOnMissingSubKey: false);
            }
        }
        catch (Exception)
        {
            // 旧键清理失败不影响本次登记
        }
    }

    private static string? ReadRecordedBranch(string appDir) => BranchPaths.ReadRecordedBranch(appDir);

    private static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;

        try
        {
            return string.Equals(
                Path.GetFullPath(left!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static long EstimateSizeMb(string dir)
    {
        try
        {
            long bytes = 0;
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(f).Length; } catch { }
            }
            return bytes / (1024 * 1024);
        }
        catch
        {
            return 0;
        }
    }

    private static string Quote(string path) => "\"" + path + "\"";
}
