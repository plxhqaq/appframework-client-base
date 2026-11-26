using System.IO;
using AppFramework.Installer.Models;
using Microsoft.Win32;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 已装检测器：1:1 移植 .iss [Code] 的 Need* 判定，不另起炉灶。
/// 全部走 64 位注册表视图（对齐 ArchitecturesInstallIn64BitMode=x64compatible 下的 HKLM64）。
/// </summary>
public static class InstalledComponentProber
{
    /// <summary>返回 true 表示「已安装」，引擎据此跳过该步。</summary>
    public static bool IsInstalled(DetectionDef? detection)
    {
        if (detection is null || string.IsNullOrEmpty(detection.Type))
            return false;

        return detection.Type switch
        {
            "UninstallEntry" => HasUninstallEntry(detection.Pattern ?? string.Empty),
            "RegistryKey" => RegistryKeyExists(detection),
            "RegistryValue" => RegistryValuePresent(detection),
            "PythonInstalled" => IsPythonInstalled(),
            "NpcapInstalled" => IsNpcapInstalled(),
            "FileExists" => File.Exists(Expand(detection.Path ?? string.Empty)),
            _ => false,
        };
    }

    /// <summary>.iss IsUninstallEntryPresent：遍历 HKLM64 Uninstall 子键 DisplayName 大小写不敏感包含匹配。</summary>
    public static bool HasUninstallEntry(string fragment)
    {
        if (string.IsNullOrEmpty(fragment)) return false;
        using RegistryKey? root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
            .OpenSubKey(InstallerConstants.UninstallRootKey);
        if (root is null) return false;

        foreach (string name in root.GetSubKeyNames())
        {
            try
            {
                using RegistryKey? sub = root.OpenSubKey(name);
                object? dn = sub?.GetValue("DisplayName");
                if (dn is string displayName &&
                    displayName.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch
            {
                // 无权限/异常子键跳过
            }
        }
        return false;
    }

    private static bool RegistryKeyExists(DetectionDef d)
    {
        using RegistryKey? hive = OpenHive(d.Hive);
        using RegistryKey? key = hive?.OpenSubKey(d.Key ?? string.Empty);
        return key is not null;
    }

    private static bool RegistryValuePresent(DetectionDef d)
    {
        using RegistryKey? hive = OpenHive(d.Hive);
        using RegistryKey? key = hive?.OpenSubKey(d.Key ?? string.Empty);
        return key?.GetValue(d.Value ?? string.Empty) is not null;
    }

    /// <summary>.iss IsPythonInstalled：PythonCore\3.13\InstallPath（含 -32）或 C:\Python313\python.exe。</summary>
    public static bool IsPythonInstalled()
    {
        using RegistryKey? hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        if (HasValue(hklm64, @"SOFTWARE\Python\PythonCore\3.13\InstallPath", null)
            || HasValue(hklm64, @"SOFTWARE\Python\PythonCore\3.13-32\InstallPath", null))
            return true;
        return File.Exists(@"C:\Python313\python.exe");
    }

    /// <summary>.iss IsNpcapInstalled：服务键（64/32 视图任一）或 %sys%\npcap.dll。</summary>
    public static bool IsNpcapInstalled()
    {
        const string svcKey = @"SYSTEM\CurrentControlSet\Services\npcap";
        using RegistryKey? hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? hklm32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        if (hklm64?.OpenSubKey(svcKey) is not null || hklm32?.OpenSubKey(svcKey) is not null)
            return true;
        return File.Exists(Path.Combine(Environment.SystemDirectory, "npcap.dll"));
    }

    private static RegistryKey OpenHive(string? hive)
    {
        RegistryHive h = hive?.Equals("HKCU", StringComparison.OrdinalIgnoreCase) == true
            ? RegistryHive.CurrentUser
            : RegistryHive.LocalMachine;
        return RegistryKey.OpenBaseKey(h, RegistryView.Registry64);
    }

    private static bool HasValue(RegistryKey? baseKey, string subKey, string? valueName)
    {
        using RegistryKey? key = baseKey?.OpenSubKey(subKey);
        if (key is null) return false;
        object? v = key.GetValue(valueName ?? string.Empty);
        return v is not null && !string.IsNullOrEmpty(v.ToString());
    }

    /// <summary>展开 %SYS% / %WINDIR% 之类的环境占位。</summary>
    private static string Expand(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        path = path.Replace("%SYS%", Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase);
        path = path.Replace("%WINDIR%", Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);
        return Environment.ExpandEnvironmentVariables(path);
    }
}
