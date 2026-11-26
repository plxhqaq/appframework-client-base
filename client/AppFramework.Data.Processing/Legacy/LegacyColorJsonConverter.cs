using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>
    /// 老程序分级颜色解析：Newtonsoft 把 <c>System.Drawing.Color</c> 写成
    /// <c>{"A":255,"R":0,"G":128,"B":255,"Name":"...","IsKnownColor":true,...}</c> 对象，
    /// 个别手改档案可能写成 <c>"#AARRGGBB"</c>/<c>"#RRGGBB"</c>/颜色名。
    /// 统一归一为 <c>#AARRGGBB</c>（便于区分「透明背景」与「未设置」），由调用方按需裁剪为 <c>#RRGGBB</c>。
    /// </summary>
    internal sealed class LegacyColorJsonConverter : JsonConverter<string>
    {
        /// <summary>null 也交给本转换器（返回空串），避免 string 属性被写成 null</summary>
        public override bool HandleNull => true;

        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Null:
                    return string.Empty;

                case JsonTokenType.String:
                    return Normalize(reader.GetString());

                case JsonTokenType.StartObject:
                    byte a = 255, r = 0, g = 0, b = 0;
                    string? name = null;
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject)
                        {
                            break;
                        }

                        if (reader.TokenType != JsonTokenType.PropertyName)
                        {
                            reader.Skip();
                            continue;
                        }

                        string property = reader.GetString() ?? string.Empty;
                        reader.Read();
                        switch (property)
                        {
                            case "A":
                                a = ReadByte(ref reader, 255);
                                break;
                            case "R":
                                r = ReadByte(ref reader, 0);
                                break;
                            case "G":
                                g = ReadByte(ref reader, 0);
                                break;
                            case "B":
                                b = ReadByte(ref reader, 0);
                                break;
                            case "Name":
                                name = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                                break;
                            default:
                                reader.Skip();
                                break;
                        }
                    }

                    // Newtonsoft 对 Color.Transparent 会写成 A=0 的对象；Name 仅作兜底
                    if (a == 0 || string.Equals(name, "Transparent", StringComparison.OrdinalIgnoreCase))
                    {
                        return "#00000000";
                    }

                    return $"#{a:X2}{r:X2}{g:X2}{b:X2}";

                default:
                    reader.Skip();
                    return string.Empty;
            }
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value);
        }

        private static byte ReadByte(ref Utf8JsonReader reader, byte fallback)
        {
            return reader.TokenType switch
            {
                JsonTokenType.Number when reader.TryGetByte(out byte value) => value,
                JsonTokenType.Number => (byte)Math.Clamp(reader.GetDouble(), 0, 255),
                JsonTokenType.String when byte.TryParse(reader.GetString(), out byte parsed) => parsed,
                _ => fallback
            };
        }

        /// <summary>归一化字符串形态（#AARRGGBB / #RRGGBB / 颜色名），无法识别时返回空串。</summary>
        private static string Normalize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string value = text.Trim();
            if (value.StartsWith('#'))
            {
                string hex = value[1..];
                if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
                {
                    return $"#{argb:X8}";
                }

                if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
                {
                    return $"#FF{rgb:X6}";
                }

                return string.Empty;
            }

            return value.ToLowerInvariant() switch
            {
                "transparent" => "#00000000",
                "black" => "#FF000000",
                "white" => "#FFFFFFFF",
                "red" => "#FFFF0000",
                "green" => "#FF008000",
                "blue" => "#FF0000FF",
                "yellow" => "#FFFFFF00",
                "orange" => "#FFFFA500",
                "gray" or "grey" => "#FF808080",
                "darkgray" or "darkgrey" => "#FFA9A9A9",
                "lightgray" or "lightgrey" => "#FFD3D3D3",
                "cyan" => "#FF00FFFF",
                "magenta" => "#FFFF00FF",
                "purple" => "#FF800080",
                _ => string.Empty
            };
        }
    }
}
