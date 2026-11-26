using System.Security.Cryptography;
using AppFramework.Core.Licensing;

namespace AppFramework.Client.Tests.Licensing;

/// <summary>
/// 授权缓存二进制容器（LicenseCacheBinaryCodec）的编解码契约：
/// ① 全字段往返（含 null 与带时区偏移的时间，跨时区/夏令时才算得准剩余天数）；
/// ② 任一字节被改 → HMAC 不符必须拒绝；换密钥 → 拒绝；
/// ③ 截断 / 错误 magic / 更高版本 / 未知 flags / 超长 payload / 尾部多余字节 → 返回 false 且不抛；
/// ④ 调用方传入超 u16 的字符串 → Encode 抛 ArgumentException（写入路径属于本程序 bug，不能静默截断）。
/// </summary>
public sealed class LicenseCacheBinaryCodecTests
{
    /// <summary>固定密钥：容器格式里只有 HMAC，不含随机盐，故测试可完全确定</summary>
    private static readonly byte[] Key = [.. Enumerable.Range(0, 32).Select(static i => (byte)(i + 1))];

    /// <summary>全字段填满的样本：时间带非 0 时区偏移（+08:00 / -05:00），Nepal 之外还有 15 分钟偏移场景</summary>
    private static LicenseCacheDocument SampleDocument() => new()
    {
        SnapshotToken = "AFLIC2.eyJhcHAiOiJmdWxsIn0.c2lnbmF0dXJl",
        OfflineLicenseCode = "AF3-ABCD-EFGH-IJKL-MNOP-QRST-UVWX-YZ01-2345-6789",
        LastServerTimeUtc = new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.FromHours(8)),
        LastLocalUtc = new DateTimeOffset(2026, 5, 6, 0, 8, 9, TimeSpan.FromMinutes(345)),
        MaxSeenLocalUtc = new DateTimeOffset(2026, 5, 6, 1, 2, 3, TimeSpan.FromMinutes(-300)),
        LastNotifiedDate = "2026-05-06",
    };

    [Fact]
    public void EncodeThenDecode_AllFieldsFilled_RoundTripsExactly()
    {
        LicenseCacheDocument original = SampleDocument();

        byte[] bytes = LicenseCacheBinaryCodec.Encode(original, Key);

        Assert.True(LicenseCacheBinaryCodec.TryDecode(bytes, Key, out LicenseCacheDocument? decoded));
        Assert.NotNull(decoded);
        Assert.Equal(original.SnapshotToken, decoded!.SnapshotToken);
        Assert.Equal(original.OfflineLicenseCode, decoded.OfflineLicenseCode);
        Assert.Equal(original.LastServerTimeUtc, decoded.LastServerTimeUtc);
        Assert.Equal(original.LastLocalUtc, decoded.LastLocalUtc);
        Assert.Equal(original.MaxSeenLocalUtc, decoded.MaxSeenLocalUtc);
        Assert.Equal(original.LastNotifiedDate, decoded.LastNotifiedDate);

        // 偏移必须原样保留（不是统一折成 UTC）：否则跨时区机器的剩余天数会漂移
        Assert.Equal(TimeSpan.FromHours(8), decoded.LastServerTimeUtc!.Value.Offset);
        Assert.Equal(TimeSpan.FromMinutes(-300), decoded.MaxSeenLocalUtc!.Value.Offset);
        Assert.Equal(TimeSpan.FromMinutes(345), decoded.LastLocalUtc!.Value.Offset);
    }

    [Fact]
    public void EncodeThenDecode_AllFieldsNull_RoundTripsAsNull()
    {
        byte[] bytes = LicenseCacheBinaryCodec.Encode(new LicenseCacheDocument(), Key);

        Assert.True(LicenseCacheBinaryCodec.TryDecode(bytes, Key, out LicenseCacheDocument? decoded));
        Assert.NotNull(decoded);
        Assert.Null(decoded!.SnapshotToken);
        Assert.Null(decoded.OfflineLicenseCode);
        Assert.Null(decoded.LastServerTimeUtc);
        Assert.Null(decoded.LastLocalUtc);
        Assert.Null(decoded.MaxSeenLocalUtc);
        Assert.Null(decoded.LastNotifiedDate);
    }

    [Fact]
    public void EncodeThenDecode_ChineseAndEmoji_UseUtf8LengthNotCharCount()
    {
        var original = new LicenseCacheDocument { SnapshotToken = "授权到期：2026-05-06 ✅", LastNotifiedDate = "2026-05-06" };

        byte[] bytes = LicenseCacheBinaryCodec.Encode(original, Key);

        Assert.True(LicenseCacheBinaryCodec.TryDecode(bytes, Key, out LicenseCacheDocument? decoded));
        Assert.Equal(original.SnapshotToken, decoded!.SnapshotToken);
    }

    [Fact]
    public void TryDecode_AnyTamperedByte_IsRejected()
    {
        byte[] bytes = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);

        // 逐字节翻一位：头部破坏走结构校验、payload 破坏走 HMAC，无论哪条路径都必须判 false
        for (int i = 0; i < bytes.Length; i++)
        {
            byte[] tampered = [.. bytes];
            tampered[i] ^= 0x01;
            Assert.False(
                LicenseCacheBinaryCodec.TryDecode(tampered, Key, out LicenseCacheDocument? document),
                $"第 {i} 字节被篡改后仍被接受");
            Assert.Null(document);
        }
    }

    [Fact]
    public void TryDecode_DifferentKey_IsRejected()
    {
        byte[] bytes = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);
        byte[] otherKey = [.. Key];
        otherKey[0] ^= 0xFF;

        Assert.False(LicenseCacheBinaryCodec.TryDecode(bytes, otherKey, out _));
        // 空密钥一律拒绝（无密钥 = 无法校验完整性，不能当"通过"）
        Assert.False(LicenseCacheBinaryCodec.TryDecode(bytes, ReadOnlySpan<byte>.Empty, out _));
    }

    [Fact]
    public void TryDecode_TruncatedOrExtended_IsRejected()
    {
        byte[] bytes = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);

        Assert.False(LicenseCacheBinaryCodec.TryDecode(bytes.AsSpan(0, bytes.Length - 1), Key, out _));
        Assert.False(LicenseCacheBinaryCodec.TryDecode(bytes.AsSpan(0, 9), Key, out _));
        Assert.False(LicenseCacheBinaryCodec.TryDecode(ReadOnlySpan<byte>.Empty, Key, out _));

        // 尾部多一个字节（例如把两份文件拼接）：HMAC 尾部位置对不上，同样必须拒绝
        byte[] extended = [.. bytes, 0x00];
        Assert.False(LicenseCacheBinaryCodec.TryDecode(extended, Key, out _));
    }

    [Fact]
    public void TryDecode_WrongMagic_IsRejected()
    {
        byte[] bytes = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);
        bytes[0] = (byte)'X';

        Assert.False(LicenseCacheBinaryCodec.TryDecode(bytes, Key, out _));
    }

    [Fact]
    public void TryDecode_HigherVersionOrUnknownFlags_IsRejected()
    {
        // 更高版本 = 由更新的客户端写入：本版本不猜字段含义，直接判不可用（不静默误读）
        byte[] futureVersion = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);
        futureVersion[4] = 3;
        Assert.False(LicenseCacheBinaryCodec.TryDecode(futureVersion, Key, out _));

        byte[] unknownFlags = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);
        unknownFlags[5] = 1;
        Assert.False(LicenseCacheBinaryCodec.TryDecode(unknownFlags, Key, out _));
    }

    [Fact]
    public void TryDecode_LegacyVersion1_IsRejected()
    {
        // 版本 1 = 迁移前的容器（老平台 AFLIC1 快照 / AF2 离线码，字段布局也不同）：
        // 必须拒绝，升级后按“首次在线刷新”重建；时间锚点仍由 license.state/机器级副本兜住
        byte[] legacy = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);
        legacy[4] = 1;

        Assert.False(LicenseCacheBinaryCodec.TryDecode(legacy, Key, out LicenseCacheDocument? document));
        Assert.Null(document);
    }

    [Fact]
    public void TryDecode_OversizedDeclaredPayload_IsRejectedWithoutAllocating()
    {
        byte[] bytes = LicenseCacheBinaryCodec.Encode(SampleDocument(), Key);

        // 把声明长度改成远超上限的值：必须在解析前就被上限挡掉（防超长文件耗尽内存）
        BitConverter.TryWriteBytes(bytes.AsSpan(6, 4), (uint)(LicenseCacheBinaryCodec.MaxPayloadBytes + 1));

        Assert.False(LicenseCacheBinaryCodec.TryDecode(bytes, Key, out _));
    }

    [Fact]
    public void Encode_StringLongerThanUInt16_ThrowsArgumentException()
    {
        // u16 长度前缀放不下 65536 字节 → 必须显式失败，绝不静默截断（截断后还会验签失败，更难查）
        var oversized = new LicenseCacheDocument { SnapshotToken = new string('a', ushort.MaxValue + 1) };

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => LicenseCacheBinaryCodec.Encode(oversized, Key));
        Assert.Equal("value", ex.ParamName);
    }

    [Fact]
    public void Encode_EmptyKey_ThrowsArgumentException()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => LicenseCacheBinaryCodec.Encode(new LicenseCacheDocument(), ReadOnlySpan<byte>.Empty));
        Assert.Equal("hmacKey", ex.ParamName);
    }

    [Fact]
    public void Encode_NullDocument_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => LicenseCacheBinaryCodec.Encode(null!, Key));
    }

    [Fact]
    public void Encode_IsDeterministic_AndHmacCoversHeader()
    {
        LicenseCacheDocument document = SampleDocument();

        byte[] first = LicenseCacheBinaryCodec.Encode(document, Key);
        byte[] second = LicenseCacheBinaryCodec.Encode(document, Key);

        // 同样输入必须产生同样字节（无随机盐）：否则 license.state 的写计数/比对逻辑无法复现
        Assert.Equal(first, second);

        // 容器尾部 32 字节是 HMAC，且同一内容换密钥必须不同
        byte[] otherKey = [.. Key];
        otherKey[1] ^= 0xFF;
        byte[] withOtherKey = LicenseCacheBinaryCodec.Encode(document, otherKey);
        Assert.NotEqual(
            Convert.ToHexString(first.AsSpan(first.Length - 32)),
            Convert.ToHexString(withOtherKey.AsSpan(withOtherKey.Length - 32)));

        // 反向自证：用 SHA256 之外的真实 HMAC 计算复算一遍，确保实现不是"自说自话"
        Assert.Equal(
            ComputeHmacHex(Key, first.AsSpan(0, first.Length - 32)),
            Convert.ToHexString(first.AsSpan(first.Length - 32)));
    }

    private static string ComputeHmacHex(byte[] key, ReadOnlySpan<byte> source) =>
        Convert.ToHexString(HMACSHA256.HashData(key, source));
}
