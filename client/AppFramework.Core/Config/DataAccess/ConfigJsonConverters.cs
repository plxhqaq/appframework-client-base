using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Core.Config.DataAccess
{
    /// <summary>
    /// <see cref="CultureInfo"/> 的 json 读写：磁盘上存区域名（<c>"zh-CN"</c>），与迁移前
    /// Newtonsoft 的输出完全一致，故老配置文件无需任何转换即可原样读回。
    /// <para>
    /// 【为什么要显式写转换器】Newtonsoft 把 <see cref="CultureInfo"/> 当字符串序列化是它的内建特例，
    /// System.Text.Json 没有这个特例 —— 不挂转换器会把 <see cref="CultureInfo"/> 摊开成一个对象
    /// （<c>{"Parent":"zh","DisplayName":"中文(简体，中国)", ...}</c>），既改了盘上格式又读不回来
    /// （STJ 走无参构造，<see cref="CultureInfo"/> 没有），结果就是 <c>SoftwareSettings.json</c>
    /// 一旦被保存过一次，语言设置立刻丢失。
    /// 区域名在本机不存在时读侧回退 <see cref="CultureInfo.InvariantCulture"/>，
    /// 保持「配置坏了也不抛、退回可用默认」这一贯的容错语义。
    /// </para>
    /// </summary>
    internal sealed class CultureInfoJsonConverter : JsonConverter<CultureInfo>
    {
        public override CultureInfo Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            string? name = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;

            if (string.IsNullOrWhiteSpace(name))
            {
                return CultureInfo.InvariantCulture;
            }

            try
            {
                return new CultureInfo(name);
            }
            catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException)
            {
                return CultureInfo.InvariantCulture;
            }
        }

        public override void Write(Utf8JsonWriter writer, CultureInfo value, JsonSerializerOptions options)
            => writer.WriteStringValue(value?.Name);
    }

    /// <summary>
    /// <see cref="object"/> 的 json 读取归一化：把 json 值直接映射成 CLR 基元
    /// （string / long / double / decimal / bool / null），数组产出 <c>List&lt;object?&gt;</c>、
    /// 对象产出 <c>Dictionary&lt;string, object?&gt;</c>。写入走 System.Text.Json 默认行为。
    /// <para>
    /// 【为什么必须归一化】<c>CustomSettings.Items</c> 是 <c>Dictionary&lt;string, Dictionary&lt;string, object?&gt;&gt;</c>，
    /// 是配置系统里唯一的多态面。Newtonsoft 读回的 <c>object</c> 直接就是基元（或 JToken），
    /// 而 STJ 默认会把每个值都包成 <see cref="JsonElement"/> —— 原样丢给 <c>GetValue&lt;T&gt;</c> 的调用方，
    /// <c>GetValue&lt;bool&gt;</c> 拿到的是 JsonElement 而非 bool，全部转换分支退化到默认值
    /// （现场表现为「读得到却永远返回默认」）。本转换器让「磁盘 json → object」的结果类型与迁移前一致。
    /// </para>
    /// <para>
    /// 【为什么不注册 <see cref="JsonElement"/> 而是自己推进 reader】若物件形态原样返回
    /// <see cref="JsonElement"/>，后续 <c>ConfigManager.ConvertValue</c> 还得再解一层；自己递归推进
    /// reader 可以一次把整棵树拉平成 CLR 结构，非基元目标类型的绑定由
    /// <see cref="ConfigJsonValueNormalizer"/> 兜底。递归在本转换器内部完成，不再经
    /// <see cref="JsonSerializer"/> 重新进入转换器，因此不存在重复注册/循环引用的问题。
    /// </para>
    /// </summary>
    internal sealed class JsonObjectJsonConverter : JsonConverter<object>
    {
        /// <summary>
        /// 交给 <see cref="JsonSerializer"/> 自己处理 null（保持 <c>object?</c> 属性被置为 null，
        /// 而不是把 Null 令牌送进 <see cref="Read"/>——那时 reader 已无值可读）。
        /// </summary>
        public override bool HandleNull => false;

        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => ReadValue(ref reader);

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
        {
            Type runtimeType = value?.GetType() ?? typeof(object);
            if (runtimeType == typeof(object))
            {
                // 直接 new object() 这类空对象：按运行时类型再走一次会重新进入本转换器（无限递归），
                // 它与迁移前的输出一样是一个空 json 对象
                writer.WriteStartObject();
                writer.WriteEndObject();
                return;
            }
            JsonSerializer.Serialize(writer, value, runtimeType, options);
        }

        /// <summary>
        /// 从当前令牌读出一个完整的 json 值并拉平成 CLR 对象。进入时 reader 停在值的起始令牌上，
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
                    // 整数优先：json 里的 1 读成 long（与迁移前的 Newtonsoft 一致），带小数点才落 double/decimal
                    if (reader.TryGetInt64(out long integer))
                    {
                        return integer;
                    }
                    if (reader.TryGetDecimal(out decimal money))
                    {
                        return money;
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
