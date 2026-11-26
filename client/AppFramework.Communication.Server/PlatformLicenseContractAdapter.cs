using System.Security.Cryptography;
using AppFramework.Server.Shared.Contracts;
using PlatformLicense = global::Platform.Contracts.Licensing;

namespace AppFramework.Communication.Server;

/// <summary>平台授权快照的验签结论。</summary>
public enum LicenseSnapshotVerification
{
    /// <summary>响应没有签名快照（未授权/试用关闭）。</summary>
    Missing,

    /// <summary>
    /// 快照 keyId 不在本机内置公钥中（服务端已换钥、本机仍是旧客户端）。
    /// 按方案 D11 处理为 unmanaged 并提示升级，避免一次换钥把所有存量现场锁死。
    /// </summary>
    UnknownKey,

    /// <summary>keyId 匹配但签名或绑定校验失败（被篡改/错机器/错产品/错应用）。</summary>
    Invalid,

    /// <summary>验签与绑定全部通过。</summary>
    Verified,
}

/// <summary>
/// 迁移 M6：平台授权契约 → 老端授权判定的适配层（纯函数，无 IO、无配置依赖）。
/// <para>
/// <b>信任锚固定</b>：只接受安装包注入的公钥集合（<c>LicenseToken.GetTrustedPublicKeys()</c>），
/// **绝不采信响应里的 <c>TrustedKeys</c>**——明文 HTTP 下响应可被替换，拿响应公钥验响应签名等于没有验签。
/// keyId 由内置公钥的 SPKI 指纹派生（与平台 <c>LicenseCryptography.ComputeKeyId</c> 同口径），
/// 快照的 keyId 必须落在内置集合里。
/// </para>
/// <para>
/// <b>离线码</b>：用平台 <see cref="PlatformLicense.OfflineLicenseCodec"/> 解析并验签（AF4），
/// 再核对应用键、产品键与机器码。到期判定不在这里做：平台 <c>LicenseVerifier.VerifyOfflineCode</c> 用的是本机
/// <c>UtcNow</c>，会绕过老端的时钟回拨锚点；时限由 <c>LicenseService</c> 用锚点推算的"当前时间"判定。
/// </para>
/// </summary>
public static class PlatformLicenseContractAdapter
{
    /// <summary>
    /// 校验在线响应里的签名快照，并核对应用键/产品键/机器码与期望一致。
    /// </summary>
    /// <param name="response">平台授权状态响应（其 <c>TrustedKeys</c> 被刻意忽略）。</param>
    /// <param name="pinnedPublicKeys">安装包内置公钥（SPKI Base64）。</param>
    public static LicenseSnapshotVerification VerifySnapshot(
        PlatformLicense.LicenseStatusResponse? response,
        IReadOnlyList<string> pinnedPublicKeys,
        string expectedAppKey,
        string expectedProductKey,
        string expectedMachineCode,
        out PlatformLicense.LicenseSnapshotPayload? payload,
        out string? error)
    {
        payload = null;
        error = null;

        if (response?.Snapshot is not { Length: > 0 } token)
        {
            error = "响应没有签名快照。";
            return LicenseSnapshotVerification.Missing;
        }

        Dictionary<string, string> pinned = BuildPinnedKeys(pinnedPublicKeys);
        if (pinned.Count == 0)
        {
            error = "本程序未内置授权公钥。";
            return LicenseSnapshotVerification.UnknownKey;
        }

        if (!PlatformLicense.LicenseSnapshotCodec.TryParseUnverified(
                token, out PlatformLicense.LicenseSnapshotPayload unverified, out _, out error))
        {
            return LicenseSnapshotVerification.Invalid;
        }

        if (string.IsNullOrEmpty(unverified.KeyId) || !pinned.ContainsKey(unverified.KeyId))
        {
            error = $"快照 keyId「{unverified.KeyId}」不在本机内置公钥中。";
            return LicenseSnapshotVerification.UnknownKey;
        }

        return TryVerifyTokenWithPinnedKeys(
            token, pinned, expectedAppKey, expectedProductKey, expectedMachineCode, out payload, out error)
            ? LicenseSnapshotVerification.Verified
            : LicenseSnapshotVerification.Invalid;
    }

    /// <summary>缓存快照重新验签（手改缓存即失效）：只做验签与绑定核对，不判断 keyId 是否轮换。</summary>
    public static bool TryVerifySnapshotToken(
        string? token,
        IReadOnlyList<string> pinnedPublicKeys,
        string expectedAppKey,
        string expectedProductKey,
        string expectedMachineCode,
        out PlatformLicense.LicenseSnapshotPayload? payload,
        out string? error) =>
        TryVerifyTokenWithPinnedKeys(
            token, BuildPinnedKeys(pinnedPublicKeys), expectedAppKey, expectedProductKey, expectedMachineCode,
            out payload, out error);

    /// <summary>
    /// 解析并验签平台 AF4 离线授权码，再核对应用键、产品键与机器码（到期判定交给调用方的锚点时间）。
    /// 绑定不符时 <paramref name="content"/> 仍返回解析结果，供调用方展示具体应用/产品/机器码。
    /// </summary>
    public static bool TryVerifyOfflineCode(
        string? code,
        IReadOnlyList<string> pinnedPublicKeys,
        string expectedProductKey,
        string expectedAppKey,
        string expectedMachineCode,
        out PlatformLicense.OfflineLicenseCodeContent? content,
        out string? error)
    {
        content = null;
        error = null;

        if (!PlatformLicense.OfflineLicenseCodec.TryParse(
                code, pinnedPublicKeys, out PlatformLicense.OfflineLicenseCodeContent parsed, out error))
        {
            return false;
        }

        content = parsed;

        if (!string.Equals(parsed.ProductKey, expectedProductKey, StringComparison.Ordinal))
        {
            error = $"离线码属于产品 {parsed.ProductKey}，与本机产品 {expectedProductKey} 不符。";
            return false;
        }

        if (!string.Equals(parsed.AppKey, expectedAppKey, StringComparison.Ordinal))
        {
            error = $"离线码属于应用 {parsed.AppKey}，与本机应用 {expectedAppKey} 不符。";
            return false;
        }

        if (!MachinesMatch(parsed.MachineCode, expectedMachineCode))
        {
            error = "离线码绑定的机器码与本机不符。";
            return false;
        }

        return true;
    }

    /// <summary>平台状态字符串 → 老端事实态。未知值按 <see cref="LicenseStatusKind.Unlicensed"/> 失败关闭。</summary>
    public static LicenseStatusKind MapStatus(string? status) => status switch
    {
        PlatformLicense.LicenseConventions.StatusActive => LicenseStatusKind.Active,
        PlatformLicense.LicenseConventions.StatusExpired => LicenseStatusKind.Expired,
        PlatformLicense.LicenseConventions.StatusRevoked => LicenseStatusKind.Revoked,
        PlatformLicense.LicenseConventions.StatusUnmanaged => LicenseStatusKind.Unmanaged,
        _ => LicenseStatusKind.Unlicensed,
    };

    /// <summary>平台授权类型 → 老端枚举；未知值返回 <c>null</c>（界面按"未标注"处理）。</summary>
    public static LicenseKind? MapKind(string? kind) => kind switch
    {
        PlatformLicense.LicenseConventions.KindTrial => LicenseKind.Trial,
        PlatformLicense.LicenseConventions.KindOfficial => LicenseKind.Official,
        _ => null,
    };

    /// <summary>服务端是否明确未启用授权管理（无签名快照，客户端不限制）。</summary>
    public static bool IsUnmanaged(string? status) =>
        string.Equals(status, PlatformLicense.LicenseConventions.StatusUnmanaged, StringComparison.Ordinal);

    /// <summary>机器码比较：容忍手抄的 O/I/L 与大小写（与平台 <c>LicenseVerifier</c> 同口径）。</summary>
    public static bool MachinesMatch(string? actual, string? expected)
    {
        if (string.Equals(actual, expected, StringComparison.Ordinal))
        {
            return true;
        }

        return PlatformLicense.LicenseConventions.TryNormalizeMachineCode(actual, out string left)
            && PlatformLicense.LicenseConventions.TryNormalizeMachineCode(expected, out string right)
            && string.Equals(left, right, StringComparison.Ordinal);
    }

    private static bool TryVerifyTokenWithPinnedKeys(
        string? token,
        Dictionary<string, string> pinned,
        string expectedAppKey,
        string expectedProductKey,
        string expectedMachineCode,
        out PlatformLicense.LicenseSnapshotPayload? payload,
        out string? error)
    {
        payload = null;
        error = null;

        if (pinned.Count == 0)
        {
            error = "本程序未内置授权公钥。";
            return false;
        }

        if (!PlatformLicense.LicenseSnapshotCodec.TryVerify(
                token, pinned, out PlatformLicense.LicenseSnapshotPayload verified, out error))
        {
            return false;
        }

        if (!string.Equals(verified.AppKey, expectedAppKey, StringComparison.Ordinal))
        {
            error = $"快照绑定的应用键是 {verified.AppKey}，与本机配置 {expectedAppKey} 不符。";
            return false;
        }

        if (!string.Equals(verified.ProductKey, expectedProductKey, StringComparison.Ordinal))
        {
            error = $"快照绑定的产品键是 {verified.ProductKey}，与本机 {expectedProductKey} 不符。";
            return false;
        }

        if (!MachinesMatch(verified.MachineCode, expectedMachineCode))
        {
            error = "快照绑定的机器码与本机不符。";
            return false;
        }

        payload = verified;
        return true;
    }

    private static Dictionary<string, string> BuildPinnedKeys(IReadOnlyList<string> publicKeys)
    {
        var pinned = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string publicKey in publicKeys)
        {
            if (string.IsNullOrWhiteSpace(publicKey))
            {
                continue;
            }

            try
            {
                pinned[PlatformLicense.LicenseCryptography.ComputeKeyId(publicKey.Trim())] = publicKey.Trim();
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                // 内置公钥写坏属于发版问题：跳过该把，其余公钥仍可验签（全部无效时上面会返回 UnknownKey）
            }
        }

        return pinned;
    }
}
