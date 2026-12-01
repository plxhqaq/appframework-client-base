using System.IO;
using System.Text.Json;
using AppFramework.Installer.Engine.Steps;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 安装进度快照（供向导/静默 UI 反映）。<paramref name="Completed"/> 为 double：整数部分=已完成步数，
/// 小数部分是「当前步内完成度」（由支持细粒度的步骤经 <see cref="InstallContext.StepSubProgress"/> 回报），
/// 使拷贝这类重步也能让进度条连续推进，而非整段静止后跳变。
/// </summary>
public sealed record InstallProgress(double Completed, int Total, string CurrentStep);

/// <summary>
/// 清单驱动的串行安装引擎：按 manifest.steps 顺序执行（媒体步例外：<c>media/media-order.json</c>
/// 在位时其组件内次序以清单为准），承担「组件过滤 / 修复跳过 / 已装检测 /
/// 缺介质告警 / 失败中断 / 日志 / 进度」编排决策。驱动严格串行（有依赖顺序）。
/// 失败即抛中断（对齐 .iss：失败中断并留日志，不回滚已装驱动）。
/// </summary>
public sealed class InstallEngine
{
    private readonly Dictionary<string, IInstallStep> _steps;

    public InstallEngine()
    {
        IInstallStep[] impls =
        [
            new CopyFilesStep(), new CopyFileStep(), new ExtractZipStep(), new RunExeStep(),
            new PythonPackagesStep(), new WriteRegistryStep(),
            new WriteDataLocationsJsonStep(), new WriteVersionBranchJsonStep(),
            new CreateShortcutStep(), new CreateDirectoryShortcutStep(), new GrantDirectoryWriteStep(),
            new WriteServerConnectionStep(),
        ];
        _steps = impls.ToDictionary(s => s.HandlesType, StringComparer.OrdinalIgnoreCase);
    }

    public void Run(InstallContext ctx, IProgress<InstallProgress>? progress, CancellationToken ct = default)
    {
        // 勾选 app 且需应用文件（首装/升级/修复）→ 先展开内嵌载荷
        if (ctx.IsComponentSelected("app"))
            PayloadExtractor.ExtractAppPayload(ctx, null);

        // 一次性迁移：清掉旧 Inno 装机登记（修复模式不动）
        if (!ctx.IsRepair && ctx.IsComponentSelected("app"))
            InnoMigration.SilentUninstallLegacy(ctx);

        // 媒体步执行序只信顺序清单（合成完整包的媒体是按组件挑选的，清单聚合了各媒体组件的 installOrder）；
        // 缺省时 OrderMediaSteps 原样返回，即旧「外置 media 目录 + steps 串行」行为。
        MediaOrderSnapshot? mediaOrder = MediaOrderSnapshot.TryLoad(ctx.MediaRoot, ctx.Logger);
        List<StepDef> executable = OrderMediaSteps([.. ctx.Manifest.Steps], mediaOrder);
        int total = executable.Count;
        int completed = 0;
        var warnings = new List<string>();

        foreach (StepDef step in executable)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new InstallProgress(completed, total, step.DisplayName));

            if (!ctx.IsComponentSelected(step.Component))
            {
                ctx.Logger.Info($"跳过（未勾选组件 {step.Component}）：{step.DisplayName}");
                completed++;
                continue;
            }

            // 修复模式：仅跑应用相关（component==app 或无组件），驱动/Python/工具一律跳过（对齐 .iss IsRepairMode）
            if (ctx.IsRepair && !string.IsNullOrEmpty(step.Component)
                && !string.Equals(step.Component, "app", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Logger.Info($"跳过（修复模式不重装）：{step.DisplayName}");
                completed++;
                continue;
            }

            // 已装检测：命中即跳过（对齐 .iss Need* Check）
            if (step.Detection is not null && InstalledComponentProber.IsInstalled(step.Detection))
            {
                ctx.Logger.Info($"跳过（已安装）：{step.DisplayName}");
                completed++;
                continue;
            }

            // 缺介质：驱动/Python/WPS 需 media。完整包组合可只携带部分媒体组件，故按该步引用的
            // 每个 media/ 文件逐一判在位；缺失记告警并跳过，绝不静默当成已装。
            if (RequiresMedia(step) && !StepMediaPresent(ctx, step, out string? missingMediaRef))
            {
                string msg = missingMediaRef is null
                    ? $"缺少安装介质，已跳过：{step.DisplayName}（如需安装请放入 media/ 后重试）"
                    : $"缺少安装介质，已跳过：{step.DisplayName}（如需安装请补齐 media/ 下的 {missingMediaRef} 后重试）";
                ctx.Logger.Warn(msg);
                warnings.Add(msg);
                completed++;
                continue;
            }

            if (string.Equals(step.Type, "WriteRegistry", StringComparison.OrdinalIgnoreCase))
                EnsureUninstallArtifacts(ctx); // 写注册表前确保卸载副本与已装清单就位

            if (!_steps.TryGetValue(step.Type, out IInstallStep? impl))
                throw new InstallStepException($"未知步骤类型：{step.Type}（step={step.Id}）");

            ctx.Logger.Info($"执行步骤：{step.DisplayName}");
            // 注入「步内子进度」回传：把 0..1 映射到 [completed, completed+1) 区间，让重步也能连续报进度。
            double stepBase = completed;
            ctx.StepSubProgress = frac =>
                progress?.Report(new InstallProgress(stepBase + Math.Clamp(frac, 0d, 1d), total, step.DisplayName));
            try
            {
                impl.Execute(ctx, step); // 失败抛 InstallStepException，向上传播中断
            }
            finally
            {
                ctx.StepSubProgress = null;
            }
            completed++;
        }

        progress?.Report(new InstallProgress(total, total, "完成"));

        if (warnings.Count > 0)
            ctx.Logger.Warn($"安装完成，但有 {warnings.Count} 项因缺介质被跳过。");
        else
            ctx.Logger.Info("=== 安装流程结束 ===");
    }

    private static bool RequiresMedia(StepDef step) =>
        step.Type is "RunExe" or "PythonPackages" or "ExtractZip"
        || (step.Type == "CopyFile" && (step.Source ?? "").StartsWith("media/", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 被顺序清单声明的步骤，在各自组件的原槽位区间内按清单次序号重排；
    /// 未声明的步骤（含全部非媒体步）不动。无清单时原样返回（回退 steps 串行序）。
    /// </summary>
    private static List<StepDef> OrderMediaSteps(List<StepDef> steps, MediaOrderSnapshot? mediaOrder)
    {
        if (mediaOrder is null) return steps;

        var slots = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < steps.Count; i++)
        {
            if (mediaOrder.RankOf(steps[i].Component, steps[i].Id) < 0) continue;
            if (!slots.TryGetValue(steps[i].Component!, out List<int>? indices))
                slots[steps[i].Component!] = indices = new List<int>();
            indices.Add(i);
        }

        List<StepDef> result = steps;
        foreach (List<int> indices in slots.Values)
        {
            if (indices.Count < 2) continue;
            // OrderBy 稳定排序：次序号相同（不会发生，快照已去重）保持原相对序
            StepDef[] ordered = indices
                .Select(i => result[i])
                .OrderBy(s => mediaOrder.RankOf(s.Component, s.Id))
                .ToArray();
            for (int k = 0; k < indices.Count; k++)
                result[indices[k]] = ordered[k];
        }
        return result;
    }

    /// <summary>
    /// 该步引用的媒体是否全部在位（媒体键/路径按 media/ 前缀判，口径与 steps-media-index.ps1 同四键）。
    /// 步骤无任何 media/ 引用时退回旧「媒体根存在」判定。
    /// </summary>
    private static bool StepMediaPresent(InstallContext ctx, StepDef step, out string? missingMediaRef)
    {
        missingMediaRef = null;
        bool anyMediaRef = false;
        foreach (string rel in MediaRelativeRefs(step))
        {
            anyMediaRef = true;
            string abs = PathResolver.ResolveRelativeSource(ctx, rel);
            if (!File.Exists(abs) && !Directory.Exists(abs))
            {
                missingMediaRef = rel;
                return false;
            }
        }
        return anyMediaRef || PathResolver.HasMedia(ctx);
    }

    private static IEnumerable<string> MediaRelativeRefs(StepDef step)
    {
        foreach (string? value in new[] { step.Exe, step.Script, step.PackagesDir, step.Source })
            if (!string.IsNullOrEmpty(value)
                && value.StartsWith("media/", StringComparison.OrdinalIgnoreCase))
                yield return value;
    }

    /// <summary>把引导器 exe 拷入 {app}\Uninstall（卸载不依赖介质），并写已装文件清单供卸载逐条删。</summary>
    private static void EnsureUninstallArtifacts(InstallContext ctx)
    {
        try
        {
            string? dir = Path.GetDirectoryName(ctx.UninstallCopyPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            if (!string.Equals(Path.GetFullPath(ctx.UninstallCopyPath), Path.GetFullPath(ctx.SetupExePath), StringComparison.OrdinalIgnoreCase))
                File.Copy(ctx.SetupExePath, ctx.UninstallCopyPath, overwrite: true);
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"拷贝卸载副本失败（卸载将退回原 exe 路径）：{ex.Message}");
        }

        try
        {
            var doc = new
            {
                version = ctx.Version,
                // 安装产品身份（productKey：full / torque-lic …）：换家族或换变体重装时
                // CopyFilesStep 据此清理旧产品专属文件，卸载也据此定位本产品的 ARP 键与配置目录。
                branch = ResolveManifestProductKey(ctx),
                components = ctx.SelectedComponents.ToArray(),
                files = ctx.InstalledFiles,
                // 快捷方式名带分支后缀，卸载按记录删除才能与安装严格对称（旧清单无此字段 → 兜底按名推导）
                shortcuts = ctx.CreatedShortcuts,
            };
            string json = JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(ctx.InstallDirectory, InstallerConstants.InstalledManifestFileName), json);
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"写已装文件清单失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 已装清单里记录的产品身份（productKey）：以本次解析出的 <see cref="InstallContext.ProductKey"/> 为准
    /// （SetupRunner 已按「显式家族选择 + 本包变体 &gt; 清单唯一 family &gt; 已装登记 &gt; 默认家族」确定）；
    /// 它同时决定了安装目录、ARP 键与每用户配置目录，必须与它们保持一致。
    /// </summary>
    private static string ResolveManifestProductKey(InstallContext ctx) =>
        BranchPaths.Normalize(ctx.ProductKey);
}
