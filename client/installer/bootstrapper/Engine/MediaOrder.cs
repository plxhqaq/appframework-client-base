using System.IO;
using System.Text.Json;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Engine;

/// <summary>
/// <c>media/media-order.json</c>（af-media-order/1，平台合成完整全量包时聚合生成）的执行顺序快照：
/// 每个媒体组件一条 entry，installOrder 是该组件内 step id 的次序（顺序只信这份清单，
/// 文件名里的 <c>1_</c>/<c>2_</c> 前缀仅人读、不参与任何判定）。
/// 文件缺失 / JSON 损坏 / 未知协议 → null，引擎回退 manifest.steps 串行序（旧外置 media 目录无顺序清单）。
/// packageOrder（wheel 名前缀序）不在此解析：由 <c>install_python_packages.ps1</c> 直接读同一份文件。
/// </summary>
public sealed class MediaOrderSnapshot
{
    public const string SchemaValue = "af-media-order/1";
    public const string FileName = "media-order.json";

    // 组件 id →（step id → 次序号）；两层都按大小写不敏感比较（媒体键/步骤 id 语义上不分大小写）
    private readonly Dictionary<string, Dictionary<string, int>> _ranks = new(StringComparer.OrdinalIgnoreCase);

    private MediaOrderSnapshot() { }

    /// <summary>读取媒体根下的顺序清单；任何不可用情形都不中断安装（缺省=回退，损坏=告警+回退）。</summary>
    public static MediaOrderSnapshot? TryLoad(string? mediaRoot, InstallerLogger logger)
    {
        if (string.IsNullOrEmpty(mediaRoot)) return null;
        string path = Path.Combine(mediaRoot, FileName);
        if (!File.Exists(path)) return null;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return WarnProtocol();

            string? schema = root.TryGetProperty("schema", out JsonElement s) && s.ValueKind == JsonValueKind.String
                ? s.GetString() : null;
            if (schema != SchemaValue) return WarnProtocol();

            if (!root.TryGetProperty("entries", out JsonElement entries) || entries.ValueKind != JsonValueKind.Array)
                return null;

            var snapshot = new MediaOrderSnapshot();
            foreach (JsonElement entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (entry.TryGetProperty("installOrder", out JsonElement order)
                    && order.ValueKind == JsonValueKind.Array
                    && entry.TryGetProperty("mediaKey", out JsonElement keyElement)
                    && keyElement.ValueKind == JsonValueKind.String
                    && keyElement.GetString() is { Length: > 0 } mediaKey)
                {
                    var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (JsonElement id in order.EnumerateArray())
                    {
                        if (id.ValueKind != JsonValueKind.String) continue;
                        string? stepId = id.GetString();
                        if (string.IsNullOrEmpty(stepId) || ranks.ContainsKey(stepId)) continue;
                        ranks[stepId] = ranks.Count;
                    }
                    if (ranks.Count > 0) snapshot._ranks[mediaKey] = ranks;
                }
            }

            logger.Info($"已读取媒体顺序清单（{FileName}）：{snapshot._ranks.Count} 个组件按清单定序。");
            return snapshot;
        }
        catch (Exception ex)
        {
            logger.Warn($"{FileName} 解析失败（安装顺序回退清单 steps 串行序）：{ex.Message}");
            return null;
        }

        MediaOrderSnapshot? WarnProtocol()
        {
            logger.Warn($"{path} 协议不可识别（应为 {SchemaValue}），安装顺序回退清单 steps 串行序。");
            return null;
        }
    }

    /// <summary>步骤在其组件清单内的次序号；-1 = 未声明（保持原位置）。</summary>
    public int RankOf(string? component, string? stepId)
    {
        if (string.IsNullOrEmpty(component) || string.IsNullOrEmpty(stepId)) return -1;
        return _ranks.TryGetValue(component, out Dictionary<string, int>? ranks)
            && ranks.TryGetValue(stepId, out int rank) ? rank : -1;
    }
}
