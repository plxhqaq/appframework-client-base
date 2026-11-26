using System.Reflection;
using System.Text.Json;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 当前安装分支（安装器 family：full/torque/hipot/servopress）的解析与「每分支本地目录」布局。
    /// <para>
    /// 背景（配置串扰）：不同分支的安装包可以共存于同一台机器（各自独立安装目录），
    /// 若都把配置写进同一个 <c>%LocalAppData%\AppFramework\TestFramework\Config</c>，
    /// 硬件/工位/软件设置与版本分支标记会互相覆盖。因此每用户配置根按分支再加一层：
    /// <c>%LocalAppData%\AppFramework\{branch}\Config</c>。
    /// 系统库（账号/角色/登录设置）仍全局共用，见 <see cref="AppPathPlaceholder.SystemRootDirectory"/>。
    /// </para>
    /// <para>
    /// 解析时机必须早于配置初始化（<see cref="Config.Model.ConfigOptions.DefaultBaseDirectory"/> 求值），
    /// 故不依赖 ConfigManager，顺序为：
    /// ① 编译期产品身份 <c>ProductIdentity</c>（打包脚本注入，最权威：删改侧载也改不了它）；
    /// ② 安装器侧载 <c>{app}\VersionBranch.json</c> 的 <c>currentBranch</c>（旧包 / 开发机手动放入）；
    /// ③ 安装器落盘清单 <c>{app}\installed-manifest.json</c> 的 <c>branch</c>；
    /// ④ 宿主程序集元数据 <c>BranchFamily</c>（编译期裁剪标识，开发机 <c>dotnet run</c> 无侧载时的兜底）；
    /// ⑤ <c>full</c>（旧安装器或独立工具）。
    /// </para>
    /// <para>
    /// <b>安全边界</b>：第一顺位是编译期常量。安装器侧载是用户可写、可删的明文文件，
    /// 只能决定“启用哪些模块/硬件”（见 <see cref="InstallerBranchSelection"/>），
    /// 绝不能让它决定授权身份、配置目录与授权证据位置——否则删掉一个 json 就能把授权版指向另一套目录。
    /// </para>
    /// <para>
    /// 旧布局 <c>%LocalAppData%\AppFramework\TestFramework\Config</c> 不再读写，也不自动删除。
    /// </para>
    /// </summary>
    public static class AppBranchIdentity
    {
        /// <summary>无法确定分支时的默认值（与安装器清单 full 家族、旧版「空=全加载」语义一致）。</summary>
        public const string DefaultBranchName = "full";

        /// <summary>
        /// 带授权变体的产品身份键后缀（方案 §15）：<c>{family}-lic</c>。
        /// <para>
        /// 带授权与不带授权是**两种独立软件**（安装目录/配置目录/ARP 键/更新分支/互斥量全隔离，可并存），
        /// 但编译期模块与硬件裁剪、离线 media 仍只看 <c>family</c>，故本类需同时提供两者。
        /// </para>
        /// </summary>
        public const string LicensedVariantSuffix = "-lic";

        /// <summary>宿主程序集元数据键名（csproj 以 BranchFamily 写入，供 Core 反向读取编译期裁剪标识）。</summary>
        public const string BranchMetadataKey = "BranchFamily";

        /// <summary>
        /// 宿主程序集元数据键名：完整产品身份键（如 <c>torque-lic</c>），由打包脚本 <c>-p:ProductIdentity</c> 写入。
        /// <para>这是“带不带授权”的编译期事实，也是运行期身份的第一顺位来源。</para>
        /// </summary>
        public const string ProductIdentityMetadataKey = "ProductIdentity";

        /// <summary>分支名最大长度（防侧载被写坏成超长目录名）。</summary>
        private const int MaxBranchLength = 32;

        /// <summary>旧版每用户配置根目录名（分支名规范化时作为保留名，避免与旧目录同名）。</summary>
        public const string LegacyLocalConfigDirectoryName = "TestFramework";

        private const string LocalAppDataAppFolderName = "AppFramework";

        private static readonly Lazy<string> CurrentBranch = new(ResolveCurrent, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>当前安装分支（已规范化）。进程生命周期内只解析一次。</summary>
        public static string Current => CurrentBranch.Value;

        /// <summary>
        /// 当前是否为带授权变体（产品身份键以 <c>-lic</c> 结尾）。
        /// <para>注意：这只表示“身份键怎么说”，权威仍是编译期 <c>#if LICENSE_GUARD</c>——
        /// 装错包/手改侧载时只影响隔离目录，不构成安全边界。</para>
        /// </summary>
        public static bool IsLicensed => IsLicensedKey(Current);

        /// <summary>
        /// 当前产品身份对应的测试家族（<c>full-lic</c> → <c>full</c>）。
        /// 用于：安装器 <c>/FAMILY=</c>、离线 media、日志展示；绝不能把 <c>-lic</c> 混进家族判断。
        /// </summary>
        public static string Family => GetFamily(Current);

        /// <summary><c>%LocalAppData%\AppFramework</c>（系统库与各分支配置的共同父目录）。</summary>
        public static string LocalAppDataRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LocalAppDataAppFolderName);

        /// <summary>本分支的每用户目录根：<c>%LocalAppData%\AppFramework\{branch}</c>。</summary>
        public static string BranchRootDirectory => Path.Combine(LocalAppDataRoot, Current);

        /// <summary>本分支的配置根目录：<c>%LocalAppData%\AppFramework\{branch}\Config</c>。</summary>
        public static string ConfigDirectory => Path.Combine(BranchRootDirectory, "Config");

        /// <summary>
        /// 分支名规范化：空 → full；只保留字母/数字/<c>-</c>/<c>_</c>，其余替换为 <c>_</c>；
        /// 截断到 <see cref="MaxBranchLength"/>；与系统库目录名/旧目录名冲突时回退 full。
        /// 客户端与安装器各有一份同规则实现（安装器零引用应用工程，无法共享代码）。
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
                || normalized.Equals(AppPathPlaceholder.SystemDirectoryName, StringComparison.OrdinalIgnoreCase)
                || normalized.Equals(LegacyLocalConfigDirectoryName, StringComparison.OrdinalIgnoreCase))
            {
                // 不能占用系统库目录（AppFramework\System）与旧配置目录名，否则会与全局数据混淆
                return DefaultBranchName;
            }

            return normalized;
        }

        /// <summary>
        /// 解析组合（纯函数测试缝）。优先级（高 → 低）：
        /// 编译期产品身份 → 安装器侧载 → 落盘清单 branch → 程序集 BranchFamily → full。
        /// </summary>
        internal static string ResolveFrom(
            string? productIdentity,
            string? sidecarBranch,
            string? installedManifestBranch,
            string? assemblyBranch)
        {
            if (!string.IsNullOrWhiteSpace(productIdentity))
            {
                return Normalize(productIdentity);
            }

            if (!string.IsNullOrWhiteSpace(sidecarBranch))
            {
                return Normalize(sidecarBranch);
            }

            if (!string.IsNullOrWhiteSpace(installedManifestBranch))
            {
                return Normalize(installedManifestBranch);
            }

            if (!string.IsNullOrWhiteSpace(assemblyBranch))
            {
                return Normalize(assemblyBranch);
            }

            return DefaultBranchName;
        }

        /// <summary>产品身份键是否为带授权变体（纯函数，可单测）。</summary>
        public static bool IsLicensedKey(string? productKey) =>
            Normalize(productKey).EndsWith(LicensedVariantSuffix, StringComparison.OrdinalIgnoreCase);

        /// <summary>产品身份键 → 测试家族（剥掉末尾 <c>-lic</c>；剥空或非法时回落默认家族）。</summary>
        public static string GetFamily(string? productKey)
        {
            string normalized = Normalize(productKey);
            if (!normalized.EndsWith(LicensedVariantSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return normalized;
            }

            string family = normalized[..^LicensedVariantSuffix.Length];
            // 只剩 "-lic"（或剥完只剩空白）：不能让 Family 变空串，回落默认家族（与 Normalize 同口径）
            return string.IsNullOrWhiteSpace(family) ? DefaultBranchName : Normalize(family);
        }

        private static string ResolveCurrent()
        {
            string? productIdentity = TryReadAssemblyMetadata(ProductIdentityMetadataKey);
            string? sidecarBranch = TryReadSidecarBranch();
            string? installedManifestBranch = TryReadInstalledManifestBranch();
            string? assemblyBranch = TryReadAssemblyMetadata(BranchMetadataKey);

            string resolved = ResolveFrom(productIdentity, sidecarBranch, installedManifestBranch, assemblyBranch);

            // 侧载被改写/装错包：只告警不阻断，但运行期一律以二进制身份为准（否则就是“删一个 json 换一套目录”）。
            if (!string.IsNullOrWhiteSpace(productIdentity)
                && !string.IsNullOrWhiteSpace(sidecarBranch)
                && !string.Equals(Normalize(sidecarBranch), resolved, StringComparison.OrdinalIgnoreCase))
            {
                AppLogger.Warn(
                    $"安装侧载身份「{Normalize(sidecarBranch)}」与二进制身份「{resolved}」不一致（被手工改写或装错包）；"
                    + "已按二进制身份运行，配置目录与授权证据均以二进制为准。",
                    "System",
                    category: LogCategory.Security);
            }

            return resolved;
        }

        /// <summary>读 {app}\VersionBranch.json 的 currentBranch；缺失/写坏/无权限一律返回 null（绝不阻断启动）。</summary>
        private static string? TryReadSidecarBranch()
        {
            try
            {
                string sidecar = Path.Combine(
                    AppContext.BaseDirectory,
                    InstallerBranchSelection.VersionBranchFileName);
                if (!File.Exists(sidecar))
                {
                    return null;
                }

                using FileStream stream = File.OpenRead(sidecar);
                using JsonDocument document = JsonDocument.Parse(stream);
                if (!document.RootElement.TryGetProperty("currentBranch", out JsonElement element)
                    || element.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                string? branch = element.GetString();
                return string.IsNullOrWhiteSpace(branch) ? null : branch;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>读 {app}\installed-manifest.json 的 branch（安装器落盘清单）；缺失/写坏/无权限一律返回 null。</summary>
        private static string? TryReadInstalledManifestBranch()
        {
            try
            {
                string manifest = Path.Combine(
                    AppContext.BaseDirectory,
                    InstallerBranchSelection.InstalledManifestFileName);
                if (!File.Exists(manifest))
                {
                    return null;
                }

                using FileStream stream = File.OpenRead(manifest);
                using JsonDocument document = JsonDocument.Parse(stream);
                if (!document.RootElement.TryGetProperty("branch", out JsonElement element)
                    || element.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                string? branch = element.GetString();
                return string.IsNullOrWhiteSpace(branch) ? null : branch;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>读宿主程序集元数据（csproj 编译期写入）；读不到返回 null。</summary>
        private static string? TryReadAssemblyMetadata(string key)
        {
            try
            {
                Assembly? entry = Assembly.GetEntryAssembly();
                if (entry is null)
                {
                    return null;
                }

                foreach (AssemblyMetadataAttribute attribute in entry.GetCustomAttributes<AssemblyMetadataAttribute>())
                {
                    if (string.Equals(attribute.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        return attribute.Value;
                    }
                }
            }
            catch (Exception)
            {
                // 反射受限等极端情形按「无编译期标识」处理
            }

            return null;
        }
    }
}
