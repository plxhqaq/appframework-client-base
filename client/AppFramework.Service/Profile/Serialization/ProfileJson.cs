using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Service.Profile.Serialization
{
    /// <summary>
    /// 档案 / 数据链图 JSON 的统一 System.Text.Json 配置与助手（H7-B2：Newtonsoft → System.Text.Json）。
    /// <see cref="Manager.ProfileManager"/> 的磁盘持久化，以及视图层深拷贝
    /// （<c>ArchiveSettingViewModel</c> 档案克隆、<c>GraphEditorViewModel</c> 节点克隆）共用同一
    /// <see cref="Options"/>，保证「磁盘格式」与「往返行为」单一来源，避免两套序列化配置漂移。
    /// 语义对齐迁移前的 Newtonsoft 设置：缩进输出、省略 null（原 NullValueHandling.Ignore）、
    /// 不落 CLR 类型名（原 TypeNameHandling.None）；类型多态改由 <see cref="ModuleProfileSectionConverter"/>
    /// 以 ModuleId 判别、object 值由 <see cref="ProfileJsonObjectConverter"/> 拉平成 CLR 基元。
    /// </summary>
    public static class ProfileJson
    {
        /// <summary>档案序列化/反序列化统一配置（进程内单例，STJ 会在首次使用后缓存元数据）。</summary>
        public static JsonSerializerOptions Options { get; }

        static ProfileJson()
        {
            Options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                // 读回对属性名大小写不敏感：兼容开发期历史档案的 PascalCase 落盘形状
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            };
            Options.Converters.Add(new ModuleProfileSectionConverter());
            Options.Converters.Add(new ProfileJsonObjectConverter());
        }

        /// <summary>按档案配置序列化（单档案或档案列表，按声明类型处理）。</summary>
        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

        /// <summary>按档案配置反序列化；内容为 null 时返回 null，由调用方决定容错策略。</summary>
        public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

        /// <summary>JSON 往返深拷贝（与磁盘持久化同一序列化配置，行为完全一致）。</summary>
        public static T Clone<T>(T value) where T : class =>
            JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
    }

    /// <summary>
    /// <see cref="object"/> 值的 System.Text.Json 读写归一化（供 <c>GraphNode.Parameters</c> 的
    /// <c>Dictionary&lt;string, object?&gt;</c> 使用，H7-B2）。
    /// 读：把 json 值直接映射成 CLR 基元（string / long / double / decimal / bool / null），
    ///     数组产出 <c>List&lt;object?&gt;</c>、对象产出 <c>Dictionary&lt;string, object?&gt;</c>，
    ///     而不是 STJ 默认的 <see cref="JsonElement"/>——后者会让引擎侧的 <c>value is double</c> 之类
    ///     判定与 <c>Convert.ToXxx</c> 全部退化。写：按运行时类型序列化。
    /// 递归在本转换器内部推进 reader 完成，不再经 <see cref="JsonSerializer"/> 重入，无循环引用问题
    /// （与 <c>AppFramework.Core</c> 的 <c>JsonObjectJsonConverter</c> 同型，此处按档案域独立实现以免跨层耦合）。
    /// </summary>
    internal sealed class ProfileJsonObjectConverter : JsonConverter<object>
    {
        /// <summary>交给 STJ 处理 null（把 Null 令牌送进 Read 时 reader 已无值可读）。</summary>
        public override bool HandleNull => false;

        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => ReadValue(ref reader);

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
        {
            Type runtimeType = value?.GetType() ?? typeof(object);
            if (runtimeType == typeof(object))
            {
                // 裸 object：按运行时类型再走一次会重入本转换器（无限递归），输出与迁移前一致的空对象
                writer.WriteStartObject();
                writer.WriteEndObject();
                return;
            }

            JsonSerializer.Serialize(writer, value, runtimeType, options);
        }

        /// <summary>
        /// 从当前令牌读出一个完整 json 值并拉平成 CLR 对象。进入时 reader 停在值的起始令牌上，
        /// 返回时 reader 停在该值的结束令牌上（基元则原地不动）。
        /// </summary>
        private static object? ReadValue(ref Utf8JsonReader reader)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.True:
                    return true;
                case JsonTokenType.False:
                    return false;
                case JsonTokenType.Null:
                    return null;
                case JsonTokenType.String:
                    return reader.GetString();
                case JsonTokenType.Number:
                    // 整数落 long、非整数落 double：与迁移前 Newtonsoft（FloatParseHandling.Double）一致，
                    // 保住引擎侧 `value is double` 快路径。刻意不同于 Core 配置层的 decimal 取向——
                    // 图参数是工程双精度量（比率/阈值），不应被当金额读成 decimal。
                    if (reader.TryGetInt64(out long integer))
                    {
                        return integer;
                    }
                    return reader.GetDouble();
                case JsonTokenType.StartArray:
                    return ReadArray(ref reader);
                case JsonTokenType.StartObject:
                    return ReadObject(ref reader);
                default:
                    throw new JsonException($"不支持的 json 令牌：{reader.TokenType}");
            }
        }

        private static List<object?> ReadArray(ref Utf8JsonReader reader)
        {
            List<object?> items = [];
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray)
                {
                    return items;
                }
                items.Add(ReadValue(ref reader));
            }
            throw new JsonException("json 数组未闭合");
        }

        private static Dictionary<string, object?> ReadObject(ref Utf8JsonReader reader)
        {
            Dictionary<string, object?> result = new(StringComparer.Ordinal);
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    return result;
                }
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new JsonException("期望 json 属性名");
                }
                string propertyName = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    throw new JsonException("json 对象未闭合");
                }
                result[propertyName] = ReadValue(ref reader);
            }
            throw new JsonException("json 对象未闭合");
        }
    }
}
