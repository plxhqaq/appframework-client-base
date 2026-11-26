using System.Text.Json;

namespace AppFramework.Services.Backup;

/// <summary>
/// 配置备份载荷清单（ST-13 客户端自定义的 body 结构，与服务端 <c>BackupDto</c> 解耦）。
/// <para>
/// 只存“文件名 → 该 json 原文”的扁平映射：应用时逐文件写回配置根目录即可整体覆盖配置。
/// 头部信息（frameworkVersion/branch/schemaVersion）不进 body——上传时以 <c>CreateBackupRequest</c> 的独立列承载，
/// 服务端兼容矩阵据此判定，body 保持纯数据、跨版本可搬运。
/// </para>
/// </summary>
public sealed class ConfigBackupManifest
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>配置文件名（含 .json 扩展）→ 文件原文。</summary>
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static ConfigBackupManifest? FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ConfigBackupManifest>(json, Options);
        }
        catch
        {
            return null;
        }
    }
}
