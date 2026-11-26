using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace AppFramework.Core.Licensing
{
    /// <summary>
    /// 授权缓存容器的二进制编解码（纯函数，无 IO、无配置依赖）。
    /// <para>
    /// <b>为什么不用 BinaryFormatter</b>：.NET 9+ 已移除它，且不可信输入反序列化可 RCE。
    /// 这里手写定长小端格式，所有长度都做上界校验，结构不符一律 <c>false</c>（绝不抛）。
    /// </para>
    /// <para>
    /// <b>容器格式</b>（小端）：
    /// <code>
    /// 0    magic "AFLB"(4)
    /// 4    version u8 = 2
    /// 5    flags   u8 = 0
    /// 6    payloadLength u32
    /// 10   payload ...           字段顺序固定，新增只能追加并升 version
    /// ...  hmacSha256(32)        对 bytes[0 .. payloadEnd) 计算
    /// </code>
    /// payload 字段：SnapshotToken、OfflineLicenseCode、LastServerTimeUtc、LastLocalUtc、
    /// MaxSeenLocalUtc、LastNotifiedDate。
    /// 可空字段带 1 字节 presence（0=null，1=有值）；字符串 <c>[len u16][utf8]</c>；
    /// 时间 <c>[unix 秒 i64][偏移分钟 i16]</c>（保留原时区偏移，跨时区/夏令时才算得准）。
    /// </para>
    /// <para>
    /// <b>版本 2（迁移 M6）</b>：旧平台（AFLIC1 快照 / AF2 离线码）时代的版本 1 容器一律拒绝，
    /// 授权缓存按"升级后首次在线刷新"重建；时间锚点仍由 <c>license.state</c>/机器级副本兜住。
    /// </para>
    /// <para>
    /// <b>防伪层次</b>：HMAC 只防"手改/单文件替换"，权威仍是快照与离线码上的 ECDSA 签名；
    /// 密钥本身由 DPAPI 保护（见 <c>LicenseCacheStore</c>），单调锚点在 <c>license.state</c> 双存。
    /// </para>
    /// </summary>
    public static class LicenseCacheBinaryCodec
    {
        /// <summary>payload 上限：正常内容只有几百字节，1 MiB 已远超需要（防超长文件耗尽内存）。</summary>
        public const int MaxPayloadBytes = 1024 * 1024;

        private const byte CurrentVersion = 2;
        private const int HmacLength = 32;
        private const int HeaderLength = 10;

        /// <summary>字符串上限（u16 长度前缀的物理上界）。</summary>
        private const int MaxStringBytes = ushort.MaxValue;

        private static ReadOnlySpan<byte> Magic => "AFLB"u8;

        /// <summary>
        /// 编码为容器字节。内容超限抛 <see cref="ArgumentException"/>——
        /// 只在调用方传入了异常大的字符串时发生（写入路径属于"本程序自己的 bug"，静默截断更危险）。
        /// </summary>
        public static byte[] Encode(LicenseCacheDocument document, ReadOnlySpan<byte> hmacKey)
        {
            ArgumentNullException.ThrowIfNull(document);
            if (hmacKey.Length == 0)
            {
                throw new ArgumentException("HMAC 密钥不能为空。", nameof(hmacKey));
            }

            int payloadLength = MeasurePayload(document);
            if (payloadLength > MaxPayloadBytes)
            {
                throw new ArgumentException($"授权缓存内容过大（{payloadLength} 字节，上限 {MaxPayloadBytes}）。", nameof(document));
            }

            byte[] buffer = new byte[HeaderLength + payloadLength + HmacLength];
            Span<byte> span = buffer;

            Magic.CopyTo(span);
            span[4] = CurrentVersion;
            span[5] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(span[6..], (uint)payloadLength);

            int offset = HeaderLength;
            WriteNullableString(span, ref offset, document.SnapshotToken);
            WriteNullableString(span, ref offset, document.OfflineLicenseCode);
            WriteNullableTime(span, ref offset, document.LastServerTimeUtc);
            WriteNullableTime(span, ref offset, document.LastLocalUtc);
            WriteNullableTime(span, ref offset, document.MaxSeenLocalUtc);
            WriteNullableString(span, ref offset, document.LastNotifiedDate);

            Span<byte> mac = span.Slice(offset, HmacLength);
            ComputeHmac(hmacKey, span[..offset], mac);
            return buffer;
        }

        /// <summary>
        /// 解码容器字节。任何异常情形（magic/版本/flags/长度/HMAC/UTF-8 结构）都返回 false 且不抛，
        /// 由调用方按"缓存不可用"降级（删除后走离线码/首启宽限）。
        /// </summary>
        public static bool TryDecode(
            ReadOnlySpan<byte> data,
            ReadOnlySpan<byte> hmacKey,
            [NotNullWhen(true)] out LicenseCacheDocument? document)
        {
            document = null;
            if (hmacKey.Length == 0)
            {
                return false;
            }

            if (data.Length < HeaderLength + HmacLength)
            {
                return false;
            }

            if (!data[..4].SequenceEqual(Magic))
            {
                return false;
            }

            // 版本更高 = 由更新的客户端写入：本版本不猜字段含义，直接判不可用（不静默误读）
            if (data[4] != CurrentVersion)
            {
                return false;
            }

            // 未知 flags 同样保守拒绝
            if (data[5] != 0)
            {
                return false;
            }

            uint payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(data[6..]);
            if (payloadLength > MaxPayloadBytes)
            {
                return false;
            }

            int payloadEnd = HeaderLength + (int)payloadLength;
            if ((long)payloadEnd + HmacLength != data.Length)
            {
                return false;
            }

            // 先验 HMAC：结构解析放在后面，避免把"被改过"的内容喂给解析逻辑
            Span<byte> expected = stackalloc byte[HmacLength];
            ComputeHmac(hmacKey, data[..payloadEnd], expected);
            if (!CryptographicOperations.FixedTimeEquals(expected, data.Slice(payloadEnd, HmacLength)))
            {
                return false;
            }

            ReadOnlySpan<byte> payload = data[..payloadEnd];
            int offset = HeaderLength;
            LicenseCacheDocument result = new();

            if (!TryReadNullableString(payload, ref offset, out string? snapshotToken)
                || !TryReadNullableString(payload, ref offset, out string? offlineCode)
                || !TryReadNullableTime(payload, ref offset, out DateTimeOffset? lastServerTimeUtc)
                || !TryReadNullableTime(payload, ref offset, out DateTimeOffset? lastLocalUtc)
                || !TryReadNullableTime(payload, ref offset, out DateTimeOffset? maxSeenLocalUtc)
                || !TryReadNullableString(payload, ref offset, out string? lastNotifiedDate))
            {
                return false;
            }

            // 尾部必须正好结束：多出来的字节说明格式被改过
            if (offset != payloadEnd)
            {
                return false;
            }

            result.SnapshotToken = snapshotToken;
            result.OfflineLicenseCode = offlineCode;
            result.LastServerTimeUtc = lastServerTimeUtc;
            result.LastLocalUtc = lastLocalUtc;
            result.MaxSeenLocalUtc = maxSeenLocalUtc;
            result.LastNotifiedDate = lastNotifiedDate;
            document = result;
            return true;
        }

        private static void ComputeHmac(ReadOnlySpan<byte> key, ReadOnlySpan<byte> source, Span<byte> destination)
        {
            // 实例构造只接受 byte[]（会复制一次密钥）；这里用静态 span 重载，避免热路径多一次分配
            if (!HMACSHA256.TryHashData(key, source, destination, out int written) || written != HmacLength)
            {
                // 目标长度固定 32，不可能走到这里；保留显式失败而不是静默产出半个 MAC
                throw new CryptographicException("HMAC 计算失败。");
            }
        }

        private static int MeasurePayload(LicenseCacheDocument document) =>
            MeasureString(document.SnapshotToken)
            + MeasureString(document.OfflineLicenseCode)
            + MeasureTime(document.LastServerTimeUtc)
            + MeasureTime(document.LastLocalUtc)
            + MeasureTime(document.MaxSeenLocalUtc)
            + MeasureString(document.LastNotifiedDate);

        private static int MeasureString(string? value)
        {
            if (value is null)
            {
                return 1;
            }

            int length = Encoding.UTF8.GetByteCount(value);
            if (length > MaxStringBytes)
            {
                throw new ArgumentException($"授权缓存字符串超长（{length} 字节，上限 {MaxStringBytes}）。", nameof(value));
            }

            return 1 + sizeof(ushort) + length;
        }

        // presence(1) + unix 秒(8) + 偏移分钟(2)
        private static int MeasureTime(DateTimeOffset? value) => value is null ? 1 : 11;

        private static void WriteNullableString(Span<byte> target, ref int offset, string? value)
        {
            if (value is null)
            {
                target[offset++] = 0;
                return;
            }

            int length = Encoding.UTF8.GetByteCount(value);
            target[offset++] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(target[offset..], (ushort)length);
            offset += sizeof(ushort);
            Encoding.UTF8.GetBytes(value, target[offset..]);
            offset += length;
        }

        private static void WriteNullableTime(Span<byte> target, ref int offset, DateTimeOffset? value)
        {
            if (value is not { } time)
            {
                target[offset++] = 0;
                return;
            }

            target[offset++] = 1;
            BinaryPrimitives.WriteInt64LittleEndian(target[offset..], time.ToUnixTimeSeconds());
            offset += sizeof(long);
            // 偏移存整分钟（现实时区都是整分钟；历史 LMT 偏移不适用于本场景）
            BinaryPrimitives.WriteInt16LittleEndian(target[offset..], (short)time.Offset.TotalMinutes);
            offset += sizeof(short);
        }

        private static bool TryReadByte(ReadOnlySpan<byte> payload, ref int offset, out byte value)
        {
            value = 0;
            if (offset >= payload.Length)
            {
                return false;
            }

            value = payload[offset++];
            return true;
        }

        private static bool TryReadNullableString(ReadOnlySpan<byte> payload, ref int offset, out string? value)
        {
            value = null;
            if (!TryReadByte(payload, ref offset, out byte present))
            {
                return false;
            }

            if (present == 0)
            {
                return true;
            }

            if (present != 1 || offset + sizeof(ushort) > payload.Length)
            {
                return false;
            }

            ushort length = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
            offset += sizeof(ushort);
            if (offset + length > payload.Length)
            {
                return false;
            }

            // 非法 UTF-8 由 GetString 替换为 U+FFFD（不抛）：原文随后还要验签，替换后必然验签失败
            value = Encoding.UTF8.GetString(payload.Slice(offset, length));
            offset += length;
            return true;
        }

        private static bool TryReadNullableTime(ReadOnlySpan<byte> payload, ref int offset, out DateTimeOffset? value)
        {
            value = null;
            if (!TryReadByte(payload, ref offset, out byte present))
            {
                return false;
            }

            if (present == 0)
            {
                return true;
            }

            if (present != 1 || offset + sizeof(long) + sizeof(short) > payload.Length)
            {
                return false;
            }

            long seconds = BinaryPrimitives.ReadInt64LittleEndian(payload[offset..]);
            short minutes = BinaryPrimitives.ReadInt16LittleEndian(payload[(offset + sizeof(long))..]);
            offset += sizeof(long) + sizeof(short);

            // 现实时区偏移在 ±14h 内；越界视为损坏，避免构造出异常的 DateTimeOffset
            if (minutes is < -14 * 60 or > 14 * 60)
            {
                return false;
            }

            try
            {
                value = DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(TimeSpan.FromMinutes(minutes));
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }

            return true;
        }
    }
}
