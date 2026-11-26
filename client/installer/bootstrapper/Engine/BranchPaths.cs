using System.IO;
using System.Text.Json;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 产品身份键（productKey）相关的路径与命名规则。
/// <para>
/// 需求（配置串扰）：不同「产品」可以共存于同一台机器——既包括不同测试家族（full/torque/hipot），
/// 也包括同一家族的两套变体（不带授权 <c>{family}</c> 与带授权 <c>{family}-lic</c>，方案 §15）。
/// 若安装目录、ARP 卸载登记、每用户配置目录、单实例互斥体、快捷方式都共用固定名字，
/// 后装的会覆盖/误删/抢占前一个。故这些「全局命名」统一追加 productKey 后缀：
/// <list type="bullet">
/// <item>默认安装目录：<c>%ProgramFiles%\AppFramework\{productKey}</c>；</item>
/// <item>每用户配置：<c>%LocalAppData%\AppFramework\{productKey}</c>（系统库仍在 <c>AppFramework\System</c>，全局共用）；</item>
/// <item>ARP 卸载键：<c>AppFramework_{AppIdRaw}_{productKey}</c>；</item>
/// <item>单实例互斥体：<c>AppFramework-{AppGuid}-{productKey}</c>；</item>
/// <item>快捷方式：<c>{产品名}</c>（带授权版追加「（授权版）」，见 <see cref="ProductNames"/>）。</item>
/// </list>
/// 规范化规则必须与主应用 <c>AppBranchIdentity</c> 一致——安装器零引用应用工程，
/// 这份实现是刻意的本地副本（同品牌色/文案的处理方式）。
/// </para>
/// </summary>
public static class BranchPaths
{
    /// <summary>无法确定产品身份时的默认值（= <c>full</c> 家族，不带授权）。</summary>
    public const string DefaultBranchName = "full";

    /// <summary>带授权变体的产品键后缀（<c>full</c> → <c>full-lic</c>）；与主应用 <c>AppBranchIdentity.LicensedVariantSuffix</c> 一致。</summary>
    public const string LicensedVariantSuffix = "-lic";

    /// <summary>旧版每用户配置根目录名（仅用于升级/卸载兼容与人工清理提示）。</summary>
    public const string LegacyLocalConfigDirectoryName = "TestFramework";

    /// <summary>分支名最大长度（防清单被写坏成超长目录名）。</summary>
    private const int MaxBranchLength = 32;

    /// <summary><c>%LocalAppData%\AppFramework</c>（系统库与各分支配置的共同父目录）。</summary>
    public static string LocalAppDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppFramework");

    /// <summary>旧版每用户配置根（<c>%LocalAppData%\AppFramework\TestFramework</c>）；新布局不再写这里，也不自动删除。</summary>
    public static string LegacyLocalConfigRoot => Path.Combine(LocalAppDataRoot, LegacyLocalConfigDirectoryName);

    /// <summary>本产品身份的每用户配置根：<c>%LocalAppData%\AppFramework\{productKey}</c>（卸载「不保留数据」时只删本产品目录）。</summary>
    public static string LocalConfigRootFor(string? productKey) => Path.Combine(LocalAppDataRoot, Normalize(productKey));

    /// <summary>默认安装目录：<c>%ProgramFiles%\AppFramework\{productKey}</c>（与 <see cref="InstallerConstants.DefaultDirName"/> 组成父子层）。</summary>
    public static string DefaultInstallDirFor(string? productKey) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        InstallerConstants.DefaultDirName,
        Normalize(productKey));

    /// <summary>本产品身份的 ARP 卸载登记键路径（旧版固定键见 <see cref="InstallerConstants.UninstallKeyPath"/>，仅作升级兼容）。</summary>
    public static string UninstallKeyPathFor(string? productKey) =>
        InstallerConstants.UninstallKeyPath + "_" + Normalize(productKey);

    /// <summary>
    /// 本产品身份的单实例互斥体名。前缀沿用旧版 <see cref="InstallerConstants.AppMutexName"/>
    /// （= AppFramework-{AppGuid}），确保安装器只需在末尾追加 productKey 即可与主应用约定对齐。
    /// </summary>
    public static string AppMutexNameFor(string? productKey) => InstallerConstants.AppMutexName + "-" + Normalize(productKey);

    /// <summary>本产品身份键是否带授权变体后缀（<c>full-lic</c> → true）。</summary>
    public static bool IsLicensedKey(string? productKey) =>
        Normalize(productKey).EndsWith(LicensedVariantSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 从产品身份键取测试家族（剥掉 <c>-lic</c>）：<c>full-lic</c> → <c>full</c>。
    /// 家族才是 <c>#if</c> 裁剪/清单 families/离线 media 的判据，任何地方都不得把 <c>-lic</c> 混进家族判断。
    /// 空值与非法值回落 <see cref="DefaultBranchName"/>。
    /// </summary>
    public static string FamilyOf(string? productKey)
    {
        string key = Normalize(productKey);
        if (!key.EndsWith(LicensedVariantSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return key;
        }

        string family = key[..^LicensedVariantSuffix.Length];
        return family.Length == 0 ? DefaultBranchName : family;
    }

    /// <summary>
    /// 合成产品身份键：<paramref name="family"/> 先按家族归一（已带 <c>-lic</c> 会先剥掉，避免重复追加），
    /// <paramref name="licensed"/> 为 true 时追加 <see cref="LicensedVariantSuffix"/>。
    /// 变体是构建期事实（一次打包一个变体），运行期只做拼接不做切换。
    /// </summary>
    public static string WithVariant(string? family, bool licensed)
    {
        string key = Normalize(FamilyOf(family));
        if (!licensed)
        {
            return key;
        }

        // 追加后缀后仍须 ≤ MaxBranchLength：与主应用 AppBranchIdentity.Normalize 的截断口径保持一致，
        // 否则两端拼出的 productKey 不同（配置目录/互斥量就会各自为政）。
        int budget = MaxBranchLength - LicensedVariantSuffix.Length;
        if (key.Length > budget)
        {
            key = key[..budget];
        }

        return key + LicensedVariantSuffix;
    }

    /// <summary>
    /// 快捷方式显示名 = 产品名（如「绝缘耐压测试」/「绝缘耐压测试（授权版）」）。
    /// 同机多产品的产品名各不相同（含授权变体后缀），不会互相覆盖；
    /// 重名风险由 <see cref="ProductNames.Resolve"/> 的未知分支后缀兜底。
    /// </summary>
    public static string ShortcutNameFor(string productName) => productName;

    /// <summary>ARP 显示名：控制面板/设置里显示为「{产品名} {版本}」。升级/修复识别不依赖本文本。</summary>
    public static string DisplayNameFor(string productName, string version) =>
        productName + " " + version;

    /// <summary>
    /// 读 <c>{app}\installed-manifest.json</c> 记录的安装产品身份（= productKey，如 <c>full-lic</c>）；
    /// 读不到/旧清单无该字段返回 null。
    /// 卸载时以此为准：同机多产品共存时，不能靠当前 exe 或默认目录推断本来装的是哪个产品。
    /// </summary>
    public static string? ReadRecordedBranch(string appDir)
    {
        try
        {
            string path = Path.Combine(appDir, InstallerConstants.InstalledManifestFileName);
            if (!File.Exists(path)) return null;

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("branch", out JsonElement branch)
                   && branch.ValueKind == JsonValueKind.String
                ? branch.GetString()
                : null;
        }
        catch (Exception)
        {
            // 清单损坏按「未记录」处理，由调用方退回上下文解析的分支
            return null;
        }
    }

    /// <summary>
    /// 产品身份键规范化：空 → full；只保留字母/数字/<c>-</c>/<c>_</c>，其余替换为 <c>_</c>；
    /// 截断到 32 字符；与系统库目录名/旧目录名冲突时回退 full。
    /// <c>-lic</c> 后缀合法，会原样保留（见 <see cref="IsLicensedKey"/> / <see cref="FamilyOf"/>）。
    /// </summary>
    public static string Normalize(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
        {
            return DefaultBranchName;
        }

        string trimmed = branch.Trim();
        if (trimmed.Length > MaxBranchLength)
        {
            trimmed = trimmed[..MaxBranchLength];
        }

        char[] chars = trimmed.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
            {
                chars[i] = '_';
            }
        }

        string normalized = new(chars);
        if (normalized.Length == 0
            || normalized.Equals(InstallerConstants.SystemDirName, StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(LegacyLocalConfigDirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            return DefaultBranchName;
        }

        return normalized;
    }
}
