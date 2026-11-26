using System.Security.Cryptography;
using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 安装程序在应用根目录留下 <see cref="VersionBranchFileName"/>（记录安装时选定的「测试类型家族」：
    /// 分支名 + 该分支启用的模块/硬件集合）。应用启动最早时机据此把分支选择写进 <see cref="VersionBranchSettings"/>：
    /// · 装机时选「绝缘耐压」就只加载 HipotTest 模块与 TH9110 相关硬件，不必装机后再进分支页手动切换；
    /// · 应用内不再提供分支切换（需求3：分支由安装器固化），因此侧载是分支的唯一来源。
    /// 幂等口径从「一次性 bool 标记」改为「侧载内容 SHA256」：内容未变→跳过（重启/重装同分支不重复写）；
    /// 内容变了（重装另一 family 的安装包覆盖侧载）→重新应用。
    /// 语义与 <see cref="VersionBranchSettings"/> 一致：启用集合为空 = 不裁剪（全加载）。
    /// 分支名缺失/空白表示安装器未指定家族（如旧版安装器）：不应用也不记录 hash，保持既有行为。
    /// </summary>
    public static class InstallerBranchSelection
    {
        /// <summary>应用根目录下的安装期分支选择侧载文件名（与安装器约定一致，改此名需同步安装器）。</summary>
        public const string VersionBranchFileName = "VersionBranch.json";

        /// <summary>
        /// 安装器落盘清单文件名（与引导器 <c>InstallerConstants.InstalledManifestFileName</c> 一致）。
        /// 它记录本次安装的 branch / 文件集，是侧载缺失时产品身份的次级来源（见 <see cref="AppBranchIdentity"/>）。
        /// </summary>
        public const string InstalledManifestFileName = "installed-manifest.json";

        private const string MarkerSection = "Installer";
        /// <summary>最近一次已应用侧载的内容 SHA256（十六进制）；内容变更即重新应用。</summary>
        private const string BranchSelectionHashKey = "BranchSelectionHash";
        private const string LogSource = "Setting";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>侧载 JSON 结构（属性名与安装器写盘保持一致：camelCase）。</summary>
        private sealed class BranchSelection
        {
            public string? CurrentBranch { get; set; }
            public string? CurrentBranchDisplayName { get; set; }
            public string[]? EnabledModuleIds { get; set; }
            public string[]? EnabledHardwareIds { get; set; }

            /// <summary>方案 §15 新增：家族（full/torque/hipot）。**仅供自检**，不参与决策。</summary>
            public string? Family { get; set; }

            /// <summary>方案 §15 新增：本安装包是否带授权模块。**仅供自检**，不参与决策。</summary>
            public bool? LicenseGuard { get; set; }
        }

        /// <summary>
        /// 启动最早时机（组合根求值分支裁剪之前）调用：若存在安装侧载且其内容与上次已应用的不同，则把选定的分支与
        /// 启用集合写入用户配置并记录内容 hash。全程尽力而为：侧载缺失、JSON 写坏、配置落盘异常都不抛出，绝不阻断启动。
        /// </summary>
        public static void ApplyOnce(IConfigManager configManager)
        {
            if (configManager is null)
            {
                return;
            }

            string sidecar = Path.Combine(AppPathPlaceholder.AppRootDirectory, VersionBranchFileName);
            if (!File.Exists(sidecar))
            {
                return;
            }

            try
            {
                byte[] content = File.ReadAllBytes(sidecar);
                string hash = Convert.ToHexString(SHA256.HashData(content));

                // 侧载内容与上次已应用的一致（典型：重启 / 重装同分支）→ 尊重当前配置，不重复写。
                // 内容变化（重装另一 family 的安装包覆盖了侧载）→ 继续往下重新应用。
                if (string.Equals(configManager.GetValue(MarkerSection, BranchSelectionHashKey) as string, hash, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                BranchSelection? selection = JsonSerializer.Deserialize<BranchSelection>(content, JsonOptions);
                if (selection is null)
                {
                    return;
                }

                string? branch = selection.CurrentBranch;
                if (string.IsNullOrWhiteSpace(branch))
                {
                    // 安装器未指定家族 → 不写配置也不记 hash：保持「空 = 全加载」既有行为。
                    return;
                }

                string displayName = string.IsNullOrWhiteSpace(selection.CurrentBranchDisplayName)
                    ? branch
                    : selection.CurrentBranchDisplayName;

                // 跨端自检（§15.2 末条）：只记日志，不改变任何行为——
                // 幂等口径仍是「只认 currentBranch + 集合」，family/licenseGuard 不参与决策。
                WarnOnIdentityMismatch(selection, branch);

                VersionBranchSettings settings = configManager.Get<VersionBranchSettings>();
                settings.CurrentBranch = branch;
                settings.CurrentBranchDisplayName = displayName;
                // 空/缺失集合 = 不裁剪（全加载）——与安装器 full 家族的空数组语义天然一致。
                settings.EnabledModuleIds = selection.EnabledModuleIds ?? [];
                settings.EnabledHardwareIds = selection.EnabledHardwareIds ?? [];
                configManager.Set(settings);

                // 最后才记 hash：上面任何一步失败都不消费侧载，下次启动仍会重试。
                configManager.SetValue(MarkerSection, BranchSelectionHashKey, hash);
                AppLogger.Info(
                    $"已应用安装期版本分支「{displayName}」：模块 {settings.EnabledModuleIds.Length} 个、硬件 {settings.EnabledHardwareIds.Length} 个：{sidecar}",
                    LogSource, category: LogCategory.Config);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"应用安装期版本分支失败（忽略，按现有配置继续）：{ex.Message}", LogSource, category: LogCategory.Config);
            }
        }

        /// <summary>
        /// 侧载自称的 <c>family</c>/<c>licenseGuard</c> 与实际身份键不一致时告警。
        /// 场景：装错包、手工改侧载、或安装包与客户端不是同批发布。
        /// 权威仍是编译期 <c>#if LICENSE_GUARD</c>——侧载怎么写都不会凭空长出授权代码。
        /// </summary>
        private static void WarnOnIdentityMismatch(BranchSelection selection, string branch)
        {
            if (!string.IsNullOrWhiteSpace(selection.Family))
            {
                string declared = AppBranchIdentity.GetFamily(selection.Family);
                if (!string.Equals(declared, AppBranchIdentity.Family, StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.Warn(
                        $"安装侧载声称家族「{selection.Family}」，但当前产品身份键「{branch}」推得家族「{AppBranchIdentity.Family}」；“装错包/被手工改”请按身份键（目录/配置/更新通道）为准。",
                        LogSource, category: LogCategory.Config);
                }
            }

            if (selection.LicenseGuard is { } declaredGuard && declaredGuard != AppBranchIdentity.IsLicensed)
            {
                AppLogger.Warn(
                    $"安装侧载声称授权变体={declaredGuard}，但当前产品身份键「{branch}」推得授权变体={AppBranchIdentity.IsLicensed}；"
                    + "程序按二进制实际能力运行（是否存在授权代码由编译期 LicenseGuard 决定），身份键只影响隔离。",
                    LogSource, category: LogCategory.Config);
            }
        }
    }
}
