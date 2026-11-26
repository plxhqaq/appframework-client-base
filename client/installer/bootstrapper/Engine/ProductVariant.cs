using System.Reflection;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 本安装包固化的「产品身份」（方案 §15.3）：不带授权 = <c>{family}</c>，带授权 = <c>{family}-lic</c>。
/// <para>
/// 事实源是 <c>build-installer.ps1</c> 写进引导器程序集 Description 的内嵌构建清单
/// （<c>AF-MANIFEST/1|version=…|family=full|licenseGuard=false|productKey=full|…</c>；
/// 单文件产物里表现为 VERSIONINFO Comments，服务端上传安装包时读同一串自动登记分支）。
/// 一次打包只产出一个变体，运行期不可切换；向导里也不允许用户选「要不要授权」，
/// 因此变体只从包内清单读取，命令行仅作 dev 构建的兜底。
/// </para>
/// <para>
/// dev 构建（直接 <c>dotnet build</c> 引导器）没有该清单 → <see cref="HasEmbeddedVariant"/>=false，
/// 变体退回 <c>/LICENSEGUARD=1|0</c>（缺省 = 不带授权），行为与改造前完全一致。
/// </para>
/// </summary>
public static class ProductVariant
{
    /// <summary>内嵌构建清单前缀（与 <c>build-installer.ps1</c> / 服务端 <c>InstallerBuildManifest</c> 同源）。</summary>
    private const string ManifestPrefix = "AF-MANIFEST/1";

    private static readonly Lazy<(bool HasVariant, string? Family, bool Licensed)> s_embedded =
        new(ReadEmbedded, isThreadSafe: true);

    /// <summary>包内是否带有可解析的构建清单（false = dev 构建，变体由命令行决定）。</summary>
    public static bool HasEmbeddedVariant => s_embedded.Value.HasVariant;

    /// <summary>包内清单记录的测试家族（构建时的 <c>-Branch</c>）；dev 构建为 null。</summary>
    public static string? Family => s_embedded.Value.Family;

    /// <summary>包内变体是否带授权模块；dev 构建为 false（再由 <c>/LICENSEGUARD</c> 覆盖）。</summary>
    public static bool Licensed => s_embedded.Value.Licensed;

    /// <summary>
    /// 合成产品身份键：<c>{family}</c> 或 <c>{family}-lic</c>（已有后缀不会重复追加）。
    /// 见 <see cref="BranchPaths.WithVariant"/>。
    /// </summary>
    public static string BuildProductKey(string? family, bool licensed) =>
        BranchPaths.WithVariant(family, licensed);

    /// <summary>本包身份的一行描述（启动日志/向导排查用）。</summary>
    public static string Describe()
    {
        string source = HasEmbeddedVariant ? "内嵌清单" : "dev 构建（无内嵌清单）";
        string family = string.IsNullOrWhiteSpace(Family) ? "（未固化）" : Family!;
        return $"产品变体={source}；family={family}；授权={(Licensed ? "带" : "不带")}";
    }

    /// <summary>
    /// 解析引导器自身程序集 Description 里的 <c>AF-MANIFEST/1|k=v|…</c>。
    /// 解析失败一律按「无内嵌变体」处理（不阻断安装，dev 构建即走这条路）。
    /// </summary>
    private static (bool HasVariant, string? Family, bool Licensed) ReadEmbedded()
    {
        string? doc;
        try
        {
            doc = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description;
        }
        catch (Exception)
        {
            return (false, null, false);
        }

        if (string.IsNullOrWhiteSpace(doc) || !doc!.StartsWith(ManifestPrefix, StringComparison.Ordinal))
        {
            return (false, null, false);
        }

        string? family = null;
        bool licensed = false;
        bool sawLicenseGuard = false;

        // 竖线分段、key=value；值内允许逗号（modules/hardware），不允许竖线
        foreach (string segment in doc.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = segment.IndexOf('=');
            if (eq <= 0) continue;

            string key = segment[..eq].Trim();
            string value = segment[(eq + 1)..].Trim();
            if (key.Equals("family", StringComparison.OrdinalIgnoreCase))
            {
                family = string.IsNullOrWhiteSpace(value) ? null : value;
            }
            else if (key.Equals("licenseGuard", StringComparison.OrdinalIgnoreCase))
            {
                sawLicenseGuard = true;
                licensed = value.Equals("true", StringComparison.OrdinalIgnoreCase)
                           || value.Equals("1", StringComparison.Ordinal);
            }
        }

        // licenseGuard 缺失 = 旧打包脚本产物（那时还没有授权模块）→ 按不带授权处理
        return (sawLicenseGuard || family is not null, family, licensed);
    }
}
