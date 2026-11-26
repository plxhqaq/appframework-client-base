namespace AppFramework.Server.Shared.Licensing;

/// <summary>
/// 授权验签公钥锚点。迁移 M8：客户端只保留“安装包内置公钥”这一条信任根，
/// 签名/离线码解析由平台 SDK 的 <c>Platform.Contracts.Licensing</c> 完成。
/// <para>
/// <see cref="PublicKeySpkiBase64"/> 由 <c>AppFramework.Communication.Server.csproj</c> 在编译期从
/// <c>$(LicensePublicKeySpkiBase64)</c> / <c>$(LicensePublicKeyFile)</c> 生成（partial）；空串表示本构建未启用授权校验。
/// 公钥可被替换就等于没有授权，换钥必须发版客户端。
/// </para>
/// </summary>
public static partial class LicenseToken
{
    /// <summary>是否已内置可用的公钥（未内置 = 授权校验不生效）。</summary>
    public static bool IsConfigured => GetTrustedPublicKeys().Length > 0;

    /// <summary>取受信任公钥集合：常量 + 额外传入（测试/工具用），去空去重。</summary>
    public static string[] GetTrustedPublicKeys(params string[] extraKeys)
    {
        var keys = new List<string>();
        void Append(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            foreach (string part in raw.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length > 0 && !keys.Contains(part, StringComparer.Ordinal))
                {
                    keys.Add(part);
                }
            }
        }

        Append(PublicKeySpkiBase64);
        foreach (string extra in extraKeys)
        {
            Append(extra);
        }

        return [.. keys];
    }
}
