using System.Text.Json;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 站点级服务器连接配置（安装期可选）。部署方把 <c>ServerProvisioning.json</c> 放在 Setup.exe 同目录，
/// 或通过 <c>/SERVERCONFIG=</c> 指定；安装器把其中显式给出的字段合并进当前用户的
/// <c>%LocalAppData%\AppFramework\{productKey}\Config\ServerConnection.json</c>。
/// <para>
/// 该文件含 API Key 等秘密，**不得**放进仓库、安装包载荷或日志；只在受 ACL 保护的介质/目录中流转。
/// 属性名用 camelCase（与现场配置文件习惯一致），也接受 PascalCase。
/// </para>
/// </summary>
internal sealed class ServerProvisioning
{
    public const string FileName = "ServerProvisioning.json";

    public bool? Enabled { get; init; }
    public string? BaseUrl { get; init; }
    public string? HubUrl { get; init; }
    public string? AppKey { get; init; }
    public string? ApiKey { get; init; }
    public string? ProductKey { get; init; }
    public int? HeartbeatSeconds { get; init; }
    public int? ReconnectSeconds { get; init; }

    private const int MaxSecretLength = 512;

    public bool HasAny =>
        Enabled.HasValue || BaseUrl is not null || HubUrl is not null || AppKey is not null
        || ApiKey is not null || ProductKey is not null
        || HeartbeatSeconds.HasValue || ReconnectSeconds.HasValue;

    public static ServerProvisioning Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("根节点必须是 JSON 对象");
        }

        JsonElement root = document.RootElement;
        return new ServerProvisioning
        {
            Enabled = ReadBool(root, "enabled"),
            BaseUrl = ReadEndpoint(root, "baseUrl", "baseUrl"),
            HubUrl = ReadEndpoint(root, "hubUrl", "hubUrl"),
            AppKey = ReadSecret(root, "appKey"),
            ApiKey = ReadSecret(root, "apiKey"),
            ProductKey = ReadToken(root, "productKey", allowDot: false),
            HeartbeatSeconds = ReadRange(root, "heartbeatSeconds", 5, 30),
            ReconnectSeconds = ReadRange(root, "reconnectSeconds", 1, 600),
        };
    }

    private static JsonElement? Find(JsonElement root, string name)
    {
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static bool? ReadBool(JsonElement root, string name)
    {
        JsonElement? element = Find(root, name);
        if (element is null || element.Value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return element.Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new FormatException($"{name} 必须是布尔值"),
        };
    }

    private static string? ReadString(JsonElement root, string name)
    {
        JsonElement? element = Find(root, name);
        if (element is null || element.Value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.Value.ValueKind != JsonValueKind.String)
        {
            throw new FormatException($"{name} 必须是字符串");
        }

        string value = (element.Value.GetString() ?? string.Empty).Trim();
        return value.Length == 0 ? null : value;
    }

    private static string? ReadEndpoint(JsonElement root, string name, string label)
    {
        string? value = ReadString(root, name);
        if (value is null)
        {
            return null;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new FormatException($"{label} 必须是 http/https 绝对地址");
        }

        return value;
    }

    private static string? ReadSecret(JsonElement root, string name)
    {
        string? value = ReadString(root, name);
        if (value is null)
        {
            return null;
        }

        EnsureNoControlChars(value, name);
        if (value.Length > MaxSecretLength)
        {
            throw new FormatException($"{name} 超过 {MaxSecretLength} 字符上限");
        }

        return value;
    }

    private static string? ReadToken(JsonElement root, string name, bool allowDot)
    {
        string? value = ReadString(root, name);
        if (value is null)
        {
            return null;
        }

        if (value.Length > 64)
        {
            throw new FormatException($"{name} 超过 64 字符上限");
        }

        foreach (char c in value)
        {
            bool valid = char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || (allowDot && c == '.');
            if (!valid)
            {
                throw new FormatException($"{name} 只能包含字母、数字、连字符、下划线与{(allowDot ? "小圆点" : "（不允许小圆点）")}");
            }
        }

        return value;
    }

    private static int? ReadRange(JsonElement root, string name, int min, int max)
    {
        JsonElement? element = Find(root, name);
        if (element is null || element.Value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.Value.ValueKind != JsonValueKind.Number || !element.Value.TryGetInt32(out int value))
        {
            throw new FormatException($"{name} 必须是整数");
        }

        if (value < min || value > max)
        {
            throw new FormatException($"{name} 必须在 {min}–{max} 之间");
        }

        return value;
    }

    private static void EnsureNoControlChars(string value, string name)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c))
            {
                throw new FormatException($"{name} 含控制字符");
            }
        }
    }
}
