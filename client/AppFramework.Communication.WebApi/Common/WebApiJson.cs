using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.Common
{
    /// <summary>
    /// 统一的 json 序列化选项。
    /// MES、DataSend 使用全大写字段，MES 响应使用全小写，IoT 使用驼峰，命名风格互不一致，
    /// 因此不依赖任何命名策略，全部由模型上的 <see cref="JsonPropertyNameAttribute"/> 精确锁定线格式。
    /// </summary>
    internal static class WebApiJson
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            // 服务端字段大小写偶有出入，放宽匹配以提高健壮性
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            // 默认编码器会把中文转义为 \uXXXX，此处保持原文，与旧实现（Newtonsoft）的行为一致
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string Serialize<T>(T value)
        {
            return JsonSerializer.Serialize(value, Options);
        }
    }
}
