using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Service.Persistence.Models
{
    /// <summary>
    /// <see cref="PersistencePayload"/> 的读写编解码器（H7-B：Newtonsoft→System.Text.Json 版本分支迁移的单点收敛）。
    /// <para>
    /// 磁盘/库中的 <c>PayloadJson</c> 按 <see cref="PersistencePayload.Version"/> 分支解码，<c>Version</c> 分支仅用于
    /// 校验版本合法性（未知版本按脏数据抛错）。写侧一律输出 <see cref="CurrentVersion"/>（当前 2，STJ 紧凑字符串枚举）。
    /// 读侧 V1 与 V2 <strong>都用 System.Text.Json</strong>：<c>V1</c>（历史 Newtonsoft 落盘）与 <c>V2</c>（现 STJ 落盘）的磁盘形状
    /// 结构等价（同为 PascalCase、大小写敏感、枚举按成员名、整值 double 带 <c>.0</c>），STJ 能逐字段读回，无需再保留 Newtonsoft 读分支。
    /// 由 <c>PersistencePayloadCodecTests</c>（用 Newtonsoft 生成真实 V1 字节 + 手工 V1 字面量）锁定该跨读契约。
    /// </para>
    /// <para>
    /// STJ 选项必须包含 <see cref="JsonStringEnumConverter"/>：载荷内的枚举判别器
    /// （<c>PersistenceEntry.Kind</c> = <c>DataKind</c>、<c>TestItemResult.OutputAxis</c> 等）在 V1 与 V2 记录里都以
    /// <strong>字符串</strong>存储；V1 由历史 Newtonsoft（StringEnumConverter）写入成员名、V2 由 STJ 写入成员名，二者一致。
    /// 若省略该转换器，STJ 会把枚举按 int 读，既破坏代码库「枚举按名存储」的既定约定，也让 V1 历史记录的字符串枚举读回直接抛错。
    /// </para>
    /// </summary>
    public static class PersistencePayloadCodec
    {
        /// <summary>当前写出版本。将来若要再次变更格式，递增此值并在 <see cref="Deserialize"/> 增加对应分支。</summary>
        public const int CurrentVersion = 2;

        /// <summary>
        /// STJ 序列化选项：紧凑输出、字符串枚举（与 Newtonsoft 的 StringEnumConverter 对齐）。
        /// 刻意不加 <c>PropertyNameCaseInsensitive</c> / <c>JsonNamingPolicy</c>——保持 PascalCase、大小写敏感，
        /// 与 Newtonsoft 默认（也是 V1 磁盘格式）一致。
        /// </summary>
        private static readonly JsonSerializerOptions StjOptions = new()
        {
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() },
        };

        /// <summary>
        /// 序列化载荷并把 <see cref="PersistencePayload.Version"/> 置为 <see cref="CurrentVersion"/>。
        /// </summary>
        /// <returns>JSON 文本与其对应的版本号（供调用方写入 <c>PayloadVersion</c> 列）。</returns>
        public static (string Json, int Version) Serialize(PersistencePayload payload)
        {
            ArgumentNullException.ThrowIfNull(payload);
            payload.Version = CurrentVersion;
            string json = System.Text.Json.JsonSerializer.Serialize(payload, StjOptions);
            return (json, CurrentVersion);
        }

        /// <summary>
        /// 按 <paramref name="version"/> 校验版本后反序列化：<c>1</c> 与 <c>2</c> 均走 System.Text.Json（V1/V2 磁盘形状结构等价）。
        /// </summary>
        /// <param name="json">磁盘/库中读到的 JSON 文本；空白视为无数据返回 null。</param>
        /// <param name="version">来自 <c>HistoryRecordData.PayloadVersion</c> 的格式版本号。</param>
        /// <exception cref="InvalidDataException">未知版本号（调用方按脏数据/不支持处理）。</exception>
        public static PersistencePayload? Deserialize(string json, int version)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            // 1（历史 Newtonsoft 落盘）与 2（STJ 落盘）结构等价，统一用 STJ 读回；未知版本视为脏数据抛错。
            return version switch
            {
                1 or 2 => System.Text.Json.JsonSerializer.Deserialize<PersistencePayload>(json, StjOptions),
                _ => throw new InvalidDataException($"未知的 PayloadVersion：{version}"),
            };
        }
    }
}
