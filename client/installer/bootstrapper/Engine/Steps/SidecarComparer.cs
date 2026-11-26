using System.IO;
using System.Text.Json;
using AppFramework.Installer.Model;

namespace AppFramework.Installer.Engine.Steps;

/// <summary>
/// 安装期 JSON 侧载的语义比较器（B2 升级不碰数据 / B4 换家族残留清理共用）。
/// 目的：升级/重装时若待写内容与既有文件语义一致就<b>不重写</b>，让现场配置文件的
/// 内容、时间戳与人工改动痕迹保持原样；只有真正变化（换家族、换目录）才覆盖。
/// 全部方法对损坏/缺失文件返回 false（=按「需要写入」处理），绝不因解析失败中断安装。
/// </summary>
internal static class SidecarComparer
{
    /// <summary>读 {app}\DataLocations.json 的两项数据位置；文件缺失或损坏返回 false。</summary>
    public static bool TryReadDataLocations(string path, out string historyDatabaseDirectory, out string saveFilePath)
    {
        historyDatabaseDirectory = string.Empty;
        saveFilePath = string.Empty;
        if (!TryReadRoot(path, out JsonElement root)) return false;

        historyDatabaseDirectory = ReadString(root, "historyDatabaseDirectory");
        saveFilePath = ReadString(root, "saveFilePath");
        return true;
    }

    /// <summary>读 {app}\installed-manifest.json 的 branch 与 files（旧版本无 branch 时返回空串）。</summary>
    public static bool TryReadInstalledManifest(string path, out string branch, out IReadOnlyList<string> files)
    {
        branch = string.Empty;
        files = [];
        if (!TryReadRoot(path, out JsonElement root)) return false;

        branch = ReadString(root, "branch");
        files = ReadStringArray(root, "files");
        return true;
    }

    /// <summary>
    /// 既有 VersionBranch.json 的产品身份与启用集合是否与待写内容等价（展示名不参与比较）：
    /// <paramref name="productKey"/> 是待写的 <c>currentBranch</c>（= family 或 family-lic，§15.3），
    /// <paramref name="family"/> 提供模块/硬件集合。只比对这三项，family/licenseGuard 不参与。
    /// </summary>
    public static bool BranchMatches(string path, string productKey, BranchSelection family)
    {
        if (!TryReadRoot(path, out JsonElement root)) return false;

        if (!string.Equals(ReadString(root, "currentBranch"), productKey, StringComparison.OrdinalIgnoreCase))
            return false;

        return IdSetsEqual(ReadStringArray(root, "enabledModuleIds"), family.ModuleIds)
            && IdSetsEqual(ReadStringArray(root, "enabledHardwareIds"), family.HardwareIds);
    }

    /// <summary>两个用户输入路径是否等价（忽略大小写、首尾空白与结尾分隔符；空串与 null 等价）。</summary>
    public static bool PathsEqual(string? left, string? right)
    {
        static string Normalize(string? value) => (value ?? string.Empty).Trim().TrimEnd('\\', '/');
        return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 是否为「绝不随换分支清理」的应用根路径：数据主目录（{app}\Data\…）与两份安装侧载。
    /// 旧清单只应含载荷文件，这里是防御性白名单，避免任何异常清单误删用户数据。
    /// </summary>
    public static bool IsProtectedAppPath(string relativePath)
    {
        string rel = relativePath.Replace('/', '\\').TrimStart('\\');
        if (rel.StartsWith(InstallerConstants.DataDirName + "\\", StringComparison.OrdinalIgnoreCase))
            return true;

        return string.Equals(rel, InstallerConstants.DataLocationsFileName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(rel, InstallerConstants.VersionBranchFileName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(rel, InstallerConstants.InstalledManifestFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadRoot(string path, out JsonElement root)
    {
        root = default;
        if (!File.Exists(path)) return false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            root = doc.RootElement.Clone();
            return true;
        }
        catch
        {
            return false; // 损坏内容按「需要重写」处理
        }
    }

    /// <summary>按属性名忽略大小写取值（兼容人工手改或其它工具写出的 PascalCase）。</summary>
    private static bool TryGetProperty(JsonElement root, string name, out JsonElement value)
    {
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string ReadString(JsonElement root, string name) =>
        TryGetProperty(root, name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static List<string> ReadStringArray(JsonElement root, string name)
    {
        var list = new List<string>();
        if (!TryGetProperty(root, name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
            return list;

        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            string? text = item.GetString();
            if (!string.IsNullOrWhiteSpace(text)) list.Add(text.Trim());
        }

        return list;
    }

    private static bool IdSetsEqual(IEnumerable<string> left, IEnumerable<string> right)
    {
        var a = new HashSet<string>(left.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        var b = new HashSet<string>(right.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        return a.SetEquals(b);
    }
}
