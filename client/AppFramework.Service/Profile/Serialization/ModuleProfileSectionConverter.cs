using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Service.Profile.Serialization
{
    /// <summary>
    /// <see cref="IModuleProfileSection"/> 多态序列化转换器（System.Text.Json 版，H7-B2）。
    /// 写入：按运行时具体类型展开为 JSON 对象（其 ModuleId 属性即判别器，不落 CLR 类型名）。
    /// 读取：先把整段读成 <see cref="JsonElement"/>，取 moduleId 经 <see cref="ModuleProfileSectionRegistry"/>
    ///       解析具体类型，再以该具体类型反序列化整段回填；未注册模块的档案段降级为 null
    ///       （不因未知模块导致整档案反序列化失败）。
    /// 由 <see cref="ProfileJson.Options"/> 统一注册（<c>TestProfile.ModuleSection</c> 不再挂类型特性）。
    /// </summary>
    public sealed class ModuleProfileSectionConverter : JsonConverter<IModuleProfileSection>
    {
        public override IModuleProfileSection? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return null;
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("模块档案段应为 JSON 对象");
            }

            using JsonDocument doc = JsonDocument.ParseValue(ref reader);
            JsonElement root = doc.RootElement;
            string? moduleId = TryReadModuleId(root);
            Type? sectionType = ModuleProfileSectionRegistry.Resolve(moduleId);
            if (sectionType is null)
            {
                return null; // 未注册模块的档案段：降级忽略
            }

            // 以具体类型反序列化：类型注册表解析出的是实现类型，不会再次命中本（接口）转换器
            return root.Deserialize(sectionType, options) as IModuleProfileSection;
        }

        public override void Write(Utf8JsonWriter writer, IModuleProfileSection value, JsonSerializerOptions options)
        {
            // 按运行时具体类型序列化，避免以接口类型再进入本转换器造成递归
            JsonSerializer.Serialize(writer, value, value.GetType(), options);
        }

        /// <summary>取判别器 moduleId 属性值（属性名大小写不敏感，兼容历史落盘形状）。</summary>
        private static string? TryReadModuleId(JsonElement obj)
        {
            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, nameof(IModuleProfileSection.ModuleId), StringComparison.OrdinalIgnoreCase))
                {
                    return prop.Value.ValueKind == JsonValueKind.String
                        ? prop.Value.GetString()
                        : prop.Value.ToString();
                }
            }

            return null;
        }
    }
}
