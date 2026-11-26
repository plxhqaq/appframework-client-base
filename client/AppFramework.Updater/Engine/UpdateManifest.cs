using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Updater.Engine;

/// <summary>清单单文件条目（与服务端 <c>UpdateManifestEntry</c> 的 JSON 形状对齐；本地复制以零引用）。</summary>
internal sealed record UpdateFileEntry(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("size")] long Size);

/// <summary>清单根对象（<c>manifest.json</c> 的强类型镜像，与服务端 <c>UpdateManifestDto</c> 同源）。</summary>
internal sealed record UpdateManifestRoot(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("branch")] string Branch,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("gitCommit")] string? GitCommit,
    [property: JsonPropertyName("generatedAt")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("entries")] UpdateFileEntry[] Entries);

/// <summary>解析后的清单（仅保留换文件所需字段）。</summary>
internal sealed record UpdateManifestInfo(string Branch, string Version, UpdateFileEntry[] Entries);

/// <summary>清单与删除清单加载器。</summary>
internal static class ManifestLoader
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <summary>读取并校验 <c>manifest.json</c>（条目非空）。损坏/为空抛 <see cref="InvalidOperationException"/>。</summary>
    public static UpdateManifestInfo Load(string manifestPath)
    {
        string json = File.ReadAllText(manifestPath);
        UpdateManifestRoot? parsed = JsonSerializer.Deserialize<UpdateManifestRoot>(json, Options);
        if (parsed is null || parsed.Entries is null || parsed.Entries.Length == 0
            || string.IsNullOrWhiteSpace(parsed.Version))
        {
            throw new InvalidOperationException("清单为空或损坏（缺 version/entries）");
        }
        return new UpdateManifestInfo(parsed.Branch, parsed.Version, parsed.Entries);
    }

    /// <summary>
    /// 读取可选删除清单（<c>delete-list.json</c>：相对路径字符串数组，由客户端计算"本地有、目标无"后置入）。
    /// 文件不存在返回空数组（保守：不删任何东西）。
    /// </summary>
    public static string[] LoadDeleteList(string? deleteListPath)
    {
        if (string.IsNullOrWhiteSpace(deleteListPath) || !File.Exists(deleteListPath))
        {
            return [];
        }

        try
        {
            string json = File.ReadAllText(deleteListPath);
            string[]? list = JsonSerializer.Deserialize<string[]>(json, Options);
            return list ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
