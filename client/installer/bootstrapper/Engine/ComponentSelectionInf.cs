using System.IO;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 组件选择记忆（/SAVEINF 写、/LOADINF 读），以及升级时从 ARP 已装组件继承（等价 Inno 同 AppId 继承）。
/// INI 采用极简格式：[Setup] 段下 Components=app,drv_c2a4,py，可选 Family=hipot 行记录测试家族（软件分支）。
/// 旧读者忽略未知行，旧 INI 无 Family= 为常态（向后兼容）。
/// </summary>
public static class ComponentSelectionInf
{
    public static void Save(string iniPath, IEnumerable<string> components, string? familyId = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("[Setup]");
        sb.AppendLine("Components=" + string.Join(",", components));
        if (!string.IsNullOrWhiteSpace(familyId))
            sb.AppendLine("Family=" + familyId);
        File.WriteAllText(iniPath, sb.ToString());
    }

    /// <summary>读回 /SAVEINF 记忆的 Family= 行（无/空 = null；静默带 /LOADINF 时用于恢复软件分支选择）。</summary>
    public static string? LoadFamily(string iniPath)
    {
        if (!File.Exists(iniPath)) return null;
        foreach (string line in File.ReadAllLines(iniPath))
        {
            string t = line.Trim();
            if (t.StartsWith("Family=", StringComparison.OrdinalIgnoreCase))
            {
                string v = t.Substring("Family=".Length).Trim();
                return v.Length == 0 ? null : v;
            }
        }
        return null;
    }

    public static IReadOnlyList<string> Load(string iniPath)
    {
        if (!File.Exists(iniPath)) return Array.Empty<string>();
        foreach (string line in File.ReadAllLines(iniPath))
        {
            string t = line.Trim();
            if (t.StartsWith("Components=", StringComparison.OrdinalIgnoreCase))
            {
                return t.Substring("Components=".Length)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }
        return Array.Empty<string>();
    }

    /// <summary>
    /// 决定本次应装的组件集合：
    /// 1) 命令行显式 /COMPONENTS= 优先；
    /// 2) 否则 /LOADINF 指定文件；
    /// 3) 否则若是升级（已登记）继承 ARP InstalledComponents；
    /// 4) 否则用清单默认（fixed + inFull 组件）。
    /// 必选 app 恒含。<paramref name="branch"/> 指定继承哪个分支的组件集合（分支共存时 ARP 键已按分支隔离）。
    /// </summary>
    public static HashSet<string> ResolveSelected(
        CommandLineOptions options,
        Models.InstallManifest manifest,
        bool isUpgrade,
        string? branch = null)
    {
        IEnumerable<string>? source = null;

        if (options.HasExplicitComponents)
            source = options.Components;
        else if (options.LoadInfPath is not null && File.Exists(options.LoadInfPath))
            source = Load(options.LoadInfPath);
        else if (isUpgrade)
        {
            string? inherited = RegistryService.ReadInstalledComponents(branch);
            if (!string.IsNullOrWhiteSpace(inherited))
                source = inherited!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        var set = new HashSet<string>(
            source ?? manifest.Components.Where(c => c.Fixed || c.InFull).Select(c => c.Id),
            StringComparer.OrdinalIgnoreCase);

        // 必选 app 恒含
        foreach (var c in manifest.Components.Where(c => c.Fixed))
            set.Add(c.Id);

        return set;
    }
}
