namespace AppFramework.Installer.Engine;

/// <summary>
/// 对外产品名解析：快捷方式名、ARP 显示名与向导标题都用它，绝不出现 <c>AppFramework</c> 框架前缀。
/// <para>
/// 事实源是清单 <c>families[].productName</c>（服务端/现场可改中文名而不用重编代码）；
/// 旧清单没有该字段时按 family id 静态回退，保证仍显示中文名。
/// 未知 family id（服务端自定义分支）回退为「默认产品名-{id}」，保证同机多分支的快捷方式互不覆盖。
/// </para>
/// <para>
/// 应用侧（主应用）另有一份只读映射 <c>AppFramework.Core.AppInfo.AppProductName</c>：
/// 安装器零引用应用工程，这份实现是刻意的本地副本（与 <see cref="BranchPaths.Normalize"/> 同一处理方式）。
/// </para>
/// </summary>
public static class ProductNames
{
    /// <summary>无法确定分支时的产品名（与 full 家族一致）。</summary>
    public const string Default = "综合测试平台";

    /// <summary>带授权变体的产品名后缀（方案 §15）：<c>full-lic</c> → 「综合测试平台（授权版）」，与主应用 AppProductName 一致。</summary>
    public const string LicensedNameSuffix = "（授权版）";

    /// <summary>本机未识别分支时标题栏用的通用称呼（不暴露框架名）。</summary>
    public const string Generic = "应用";

    /// <summary>按 family id 查静态回退产品名；未知返回 null（大小写不敏感）。</summary>
    public static string? Lookup(string? familyId)
    {
        if (string.IsNullOrWhiteSpace(familyId))
        {
            return null;
        }

        // Normalize 只过滤非法字符并不改大小写，这里再统一小写，保证 "HIPOT"/"Hipot" 也能命中；
        // 传入合法产品身份键（如 full-lic）时先剥后缀，家族才是产品名的判据。
        return BranchPaths.FamilyOf(familyId).ToLowerInvariant() switch
        {
            "torque" => "扭矩虚位测试",
            "hipot" => "绝缘耐压测试",
            "servopress" => "伺服压机测试",
            "resistance" => "电容电阻测试",
            "motor" => "电机综合测试",
            "full" => Default,
            _ => null,
        };
    }

    /// <summary>
    /// 解析产品名：清单值优先 → 静态回退 → 未知分支用「默认产品名-{id}」保唯一；
    /// 传入的产品身份键带 <c>-lic</c> 时统一追加「（授权版）」（同机两个变体的快捷方式/ARP 才能区分）。
    /// </summary>
    public static string Resolve(string? familyId, string? manifestProductName)
    {
        if (!string.IsNullOrWhiteSpace(manifestProductName))
        {
            return ApplyVariant(manifestProductName.Trim(), familyId);
        }

        string? known = Lookup(familyId);
        if (known is not null)
        {
            return ApplyVariant(known, familyId);
        }

        string normalized = BranchPaths.FamilyOf(familyId);
        return ApplyVariant(
            string.Equals(normalized, BranchPaths.DefaultBranchName, StringComparison.OrdinalIgnoreCase)
                ? Default
                : Default + "-" + normalized,
            familyId);
    }

    /// <summary>
    /// 只解析「已知产品名」：清单值或静态回退，未知返回 null（向导标题据此退回 <see cref="Generic"/>，
    /// 避免标题出现「综合测试平台-自定义分支」这类内部命名）；带授权变体同样追加后缀。
    /// </summary>
    public static string? ResolveKnown(string? familyId, string? manifestProductName)
    {
        if (!string.IsNullOrWhiteSpace(manifestProductName))
        {
            return ApplyVariant(manifestProductName.Trim(), familyId);
        }

        string? known = Lookup(familyId);
        return known is null ? null : ApplyVariant(known, familyId);
    }

    /// <summary>带授权变体在名字后追加「（授权版）」；已含后缀不重复追加（防重装/多次解析叠加）。</summary>
    private static string ApplyVariant(string name, string? productKey) =>
        BranchPaths.IsLicensedKey(productKey) && !name.EndsWith(LicensedNameSuffix, StringComparison.Ordinal)
            ? name + LicensedNameSuffix
            : name;
}
