namespace AppFramework.Server.Shared.Identity;

/// <summary>
/// 版本分支名的统一归一与比较（服务端多分支连接、备份兼容校验共用）。
/// <para>
/// 约定：空/空白等价于客户端未切换分支时的 <c>default</c>（与
/// <c>VersionBranchSettings.DefaultBranchName</c> 一致）；比较一律忽略大小写。
/// </para>
/// </summary>
public static class BranchNames
{
    /// <summary>客户端未切换分支时的默认分支名。</summary>
    public const string Default = "default";

    /// <summary>
    /// 带授权变体的产品身份键后缀（方案 §15）：<c>{family}-lic</c>。
    /// <para>
    /// 带授权与不带授权是两种**独立产品**：分支名因此天然分成两条线（<c>full</c> 与 <c>full-lic</c>），
    /// 检查更新按 <c>Versions.Branch</c> 精确过滤，不需要额外字段。
    /// </para>
    /// </summary>
    public const string LicensedVariantSuffix = "-lic";

    /// <summary>分支名是否为带授权变体（纯后缀判定，忽略大小写）。</summary>
    public static bool IsLicensedVariant(string? branch) =>
        Normalize(branch).EndsWith(LicensedVariantSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 两个分支名是否属于同一条产品线（同为带授权变体，或同为不带授权）。
    /// <para>
    /// 「集合等价就归入已有分支」的自动归分支必须再叠这一道判据：授权变体的模块/硬件集合是按
    /// <c>BranchCatalog</c> 基础模板原样复制的（§15 明令变体不得顺带裁剪模块，单测亦断言两者集合相同），
    /// 于是 <c>torque</c> 与 <c>torque-lic</c> 的集合永远等价——只看集合会把带授权设备折叠进不带授权的
    /// 分支，检查更新时拿到非授权版的安装包（两个独立产品串台）。
    /// </para>
    /// </summary>
    public static bool SameProductLine(string? left, string? right) =>
        IsLicensedVariant(left) == IsLicensedVariant(right);

    /// <summary>归一：去首尾空白，空值回落 <see cref="Default"/>。</summary>
    public static string Normalize(string? branch) =>
        string.IsNullOrWhiteSpace(branch) ? Default : branch.Trim();

    /// <summary>两个分支名是否等价（空值按 default 处理，忽略大小写）。</summary>
    public static bool Same(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
}
