using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;

namespace AppFramework.Installer.Engine.Steps;

/// <summary>CopyFiles：把已解压的应用载荷目录递归拷到 {app}（对齐 [Files] 主输出 + recursesubdirs）。</summary>
public sealed class CopyFilesStep : IInstallStep
{
    public string HandlesType => "CopyFiles";

    public void Execute(InstallContext ctx, StepDef step)
    {
        string source = PathResolver.ResolveRelativeSource(ctx, step.Source ?? string.Empty);
        string target = PathResolver.ResolveToken(ctx, step.Target ?? "{app}");

        if (!Directory.Exists(source))
            throw new InstallStepException($"应用载荷目录不存在：{source}（内嵌载荷缺失且未提供 media）");

        // B4：换家族重装时先清掉旧分支专属的应用文件（只删旧清单内的文件，绝不碰 {app}\Data 与本地配置）。
        RemoveStaleBranchFiles(ctx, source, target);

        Directory.CreateDirectory(target);
        string backup = Path.Combine(Path.GetTempPath(), "AppFramework-install-backup");
        // 把逐文件进度回传给引擎注入的步内子进度通道（拷贝是最重的本地步，借此让进度条连续而非整段静止）。
        FileOps.CopyDirectory(ctx, source, target, backup, ctx.InstalledFiles,
            (done, totalFiles) => ctx.StepSubProgress?.Invoke(totalFiles == 0 ? 1 : (double)done / totalFiles));
        ctx.Logger.Info($"{step.DisplayName}：{source} → {target}");
    }

    /// <summary>
    /// 换家族重装：旧清单记录的 branch 与新选择不同时，删除旧载荷中不属于新载荷的应用文件，
    /// 避免 torque 包重装后遗留 HipotTest/TH9110 DLL 这种「物理裁剪失效」。
    /// 同分支升级只覆盖不删；旧清单无 branch（旧版本安装器）视为同分支，保持兼容；
    /// {app}\Data 与 DataLocations.json/VersionBranch.json 等侧载永不参与清理。
    /// </summary>
    private static void RemoveStaleBranchFiles(InstallContext ctx, string sourceDir, string targetDir)
    {
        string manifestPath = Path.Combine(targetDir, InstallerConstants.InstalledManifestFileName);
        if (!SidecarComparer.TryReadInstalledManifest(manifestPath, out string oldBranch, out IReadOnlyList<string> oldFiles))
            return;

        string newBranch = ctx.BranchSelection?.Branch ?? string.Empty;
        if (string.IsNullOrWhiteSpace(oldBranch) || string.IsNullOrWhiteSpace(newBranch)
            || string.Equals(oldBranch, newBranch, StringComparison.OrdinalIgnoreCase)
            || oldFiles.Count == 0)
            return;

        var newFiles = new HashSet<string>(
            Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(sourceDir, f).Replace('/', '\\')),
            StringComparer.OrdinalIgnoreCase);

        string targetRoot = Path.GetFullPath(targetDir)
                                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            + Path.DirectorySeparatorChar;

        int removed = 0;
        foreach (string entry in oldFiles)
        {
            string rel = entry.Replace('/', '\\');
            if (newFiles.Contains(rel) || SidecarComparer.IsProtectedAppPath(rel))
                continue;

            string full = Path.GetFullPath(Path.Combine(targetDir, rel));
            if (!full.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                continue; // 防御：清单条目越界到安装目录之外

            try
            {
                if (File.Exists(full))
                {
                    File.Delete(full);
                    removed++;
                }
            }
            catch (Exception ex)
            {
                ctx.Logger.Warn($"清理旧分支残留文件失败（保留）：{full} :: {ex.Message}");
            }
        }

        ctx.Logger.Info($"安装分支变更（{oldBranch} → {newBranch}），已清理旧分支专属文件 {removed} 个。");
    }
}

/// <summary>CopyFile：单文件拷贝（如 MiniEcatLib.dll → {app} 根，对齐 .iss L105 绑必选 app）。</summary>
public sealed class CopyFileStep : IInstallStep
{
    public string HandlesType => "CopyFile";

    public void Execute(InstallContext ctx, StepDef step)
    {
        string source = PathResolver.ResolveRelativeSource(ctx, step.Source ?? string.Empty);
        string target = PathResolver.ResolveToken(ctx, step.Target ?? "{app}");

        if (!File.Exists(source))
            throw new InstallStepException($"待拷贝文件不存在：{source}");

        string backup = Path.Combine(Path.GetTempPath(), "AppFramework-install-backup");
        FileOps.CopySingle(ctx, source, target, backup, relOverride: null, ctx.InstalledFiles);
        ctx.Logger.Info($"{step.DisplayName}：{Path.GetFileName(source)} → {target}");
    }
}

/// <summary>
/// ExtractZip：把媒体里的绿色工具 zip 解压到目标目录（如 ADB 解压到 {app}\adb，免安装、无卸载键）。
/// 目标必须位于安装目录内且不能是安装根本身（防止清单误配把 {app} 清空/覆盖）；
/// stripFirstDirectory 去掉包内统一顶层（platform-tools/），解压出的文件逐条记入已装清单供卸载清理。
/// </summary>
public sealed class ExtractZipStep : IInstallStep
{
    public string HandlesType => "ExtractZip";

    public void Execute(InstallContext ctx, StepDef step)
    {
        string source = PathResolver.ResolveRelativeSource(ctx, step.Source ?? string.Empty);
        string target = PathResolver.ResolveToken(ctx, step.Target ?? "{app}");

        if (!File.Exists(source))
            throw new InstallStepException($"待解压的媒体压缩包不存在：{source}");

        string installRoot = Path.GetFullPath(ctx.InstallDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string targetRoot = Path.GetFullPath(target)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(targetRoot, installRoot, StringComparison.OrdinalIgnoreCase)
            || !targetRoot.StartsWith(installRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InstallStepException($"解压目标必须位于安装目录内的子目录：{target}");
        }

        using var archive = ZipFile.OpenRead(source);
        List<ZipArchiveEntry> entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        int total = entries.Count;
        int batch = Math.Max(1, total / 100);
        int done = 0;

        Directory.CreateDirectory(targetRoot);
        foreach (ZipArchiveEntry entry in entries)
        {
            string rel = entry.FullName.Replace('\\', '/');
            if (step.StripFirstDirectory)
            {
                int slash = rel.IndexOf('/');
                if (slash < 0) continue; // 顶层散文件（如 README.txt）不属于工具本体
                rel = rel[(slash + 1)..];
            }

            string[] segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(s => s is "." or ".."))
                throw new InstallStepException($"压缩包条目路径非法（疑似 zip-slip）：{entry.FullName}");

            string destPath = Path.GetFullPath(Path.Combine(targetRoot, Path.Combine(segments)));
            if (!destPath.StartsWith(targetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InstallStepException($"压缩包条目路径越界（疑似 zip-slip）：{entry.FullName}");

            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            using (Stream src = entry.Open())
            using (Stream dst = File.Create(destPath))
            {
                src.CopyTo(dst);
            }

            string relInstalled = Path.GetRelativePath(ctx.InstallDirectory, destPath).Replace('\\', '/');
            if (!ctx.InstalledFiles.Contains(relInstalled))
                ctx.InstalledFiles.Add(relInstalled);

            done++;
            if (done == total || done % batch == 0)
                ctx.StepSubProgress?.Invoke((double)done / total);
        }

        ctx.Logger.Info($"{step.DisplayName}：{source} → {targetRoot}（{done} 个文件）");
    }
}

/// <summary>RunExe：驱动/Python 运行时/WPS 厂商安装器。</summary>
public sealed class RunExeStep : IInstallStep
{
    public string HandlesType => "RunExe";

    public void Execute(InstallContext ctx, StepDef step) => StepRunner.RunExe(ctx, step);
}

/// <summary>
/// PythonPackages：调用零改动复用的 install_python_packages.ps1，顺序离线 pip + import 自检。
/// 读状态文件 OK / FAIL:原因 判成败（等价 .iss CheckPythonStatus），失败抛异常中断。
/// </summary>
public sealed class PythonPackagesStep : IInstallStep
{
    public string HandlesType => "PythonPackages";

    public void Execute(InstallContext ctx, StepDef step)
    {
        string script = PathResolver.ResolveRelativeSource(ctx, step.Script ?? string.Empty);
        string packagesDir = PathResolver.ResolveRelativeSource(ctx, step.PackagesDir ?? string.Empty);
        string statusFile = PathResolver.ResolveToken(ctx, step.StatusFile ?? $"{{work}}\\install_python.status");

        if (!File.Exists(script))
            throw new InstallStepException($"未找到 Python 包安装脚本：{script}");
        if (!Directory.Exists(packagesDir))
            throw new InstallStepException($"Python 包目录不存在：{packagesDir}");

        if (File.Exists(statusFile))
            File.Delete(statusFile);

        string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -PackagesDir \"{packagesDir}\" -StatusFile \"{statusFile}\"";

        // wheel 安装顺序只信媒体顺序清单（af-media-order/1，平台合成完整包时生成；packageOrder 键）：
        // 把清单路径与组件键透传给脚本，脚本缺失时回退内置固定序。文件名 1_/2_ 前缀与 包安装顺序.txt 不再参与判定。
        string mediaRoot = ctx.MediaRoot ?? Path.Combine(ctx.SourceDirectory, "media");
        string mediaOrderFile = Path.Combine(mediaRoot, MediaOrderSnapshot.FileName);
        if (!string.IsNullOrEmpty(step.Component) && File.Exists(mediaOrderFile))
            args += $" -MediaOrderFile \"{mediaOrderFile}\" -MediaKey \"{step.Component}\"";

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        ctx.Logger.Info("安装 Python 离线包（顺序 pip + import 自检）…");
        using var proc = Process.Start(psi) ?? throw new InstallStepException("无法启动 powershell.exe");
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        if (!string.IsNullOrWhiteSpace(stdout))
            ctx.Logger.Info("  pip 输出：" + stdout.Trim());

        string status = File.Exists(statusFile) ? File.ReadAllText(statusFile).Trim() : "(缺状态文件)";
        if (status.StartsWith("OK", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Logger.Info("Python 离线包安装并 import 自检通过。");
            return;
        }

        throw new InstallStepException($"Python 离线包安装失败：{status}");
    }
}

/// <summary>WriteRegistry：写 ARP 程序和功能卸载登记（安装收尾）。</summary>
public sealed class WriteRegistryStep : IInstallStep
{
    public string HandlesType => "WriteRegistry";

    public void Execute(InstallContext ctx, StepDef step)
    {
        var svc = new RegistryService(ctx.InstallDirectory, ctx.Version);
        string components = string.Join(",", ctx.SelectedComponents);
        svc.WriteUninstallEntry(ctx.SetupExePath, ctx.UninstallCopyPath, components,
            ctx.MediaRoot ?? ctx.SourceDirectory, ctx.ProductKey, ctx.ProductName);
        ctx.Logger.Info($"已写入卸载登记（{ctx.ProductName}，产品身份：{ctx.ProductKey}，组件：{components}）。");
    }
}

/// <summary>
/// WriteDataLocationsJson：把向导选定的「历史记录数据库目录」与「存盘文件目录」写进 {app}\DataLocations.json，
/// 供应用首次启动种入用户配置（仅需一次）。两项都未选（如修复/静默）时不写，保留既有侧载。
/// 写失败仅告警不中断（不阻断已成功的文件安装）。
/// </summary>
public sealed class WriteDataLocationsJsonStep : IInstallStep
{
    public string HandlesType => "WriteDataLocationsJson";

    public void Execute(InstallContext ctx, StepDef step)
    {
        if (string.IsNullOrWhiteSpace(ctx.HistoryDatabaseDirectory) && string.IsNullOrWhiteSpace(ctx.SaveFilePath))
        {
            ctx.Logger.Info("未指定数据位置，保留既有侧载（修复/静默不重写）。");
            return;
        }

        string target = PathResolver.ResolveToken(ctx, step.Target ?? $"{{app}}\\{InstallerConstants.DataLocationsFileName}");

        // 升级不碰数据（B2）：已有侧载与新内容语义一致时不重写，保持现场文件原样。
        // 用户自定义绝对路径原样比较；空串 = 应用默认（{app}\Data\Database 与 {app}\Data\Payload）。
        if (SidecarComparer.TryReadDataLocations(target, out string existingDb, out string existingSave)
            && SidecarComparer.PathsEqual(existingDb, ctx.HistoryDatabaseDirectory)
            && SidecarComparer.PathsEqual(existingSave, ctx.SaveFilePath))
        {
            ctx.Logger.Info($"{step.DisplayName}：数据位置未变化，跳过写入（{target}）。");
            return;
        }

        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var payload = new
        {
            historyDatabaseDirectory = ctx.HistoryDatabaseDirectory ?? string.Empty,
            saveFilePath = ctx.SaveFilePath ?? string.Empty,
        };
        string json = System.Text.Json.JsonSerializer.Serialize(payload,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

        try
        {
            File.WriteAllText(target, json);
            ctx.Logger.Info($"{step.DisplayName}：{target}");
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"写数据位置侧载失败（不阻断安装）：{ex.Message}");
        }
    }
}

/// <summary>
/// WriteVersionBranchJson：把向导/静默选定的「测试家族（软件分支）」与产品身份写进 {app}\VersionBranch.json，
/// 供应用首次启动种入 VersionBranchSettings（当前分支 = productKey，装配期裁剪模块/硬件插件；空集合 = 不裁剪）。
/// 未选家族（修复/静默未带 /FAMILY）时不写，保留既有侧载（保持「空=全加载」既有行为）。
/// 写失败仅告警不中断（不阻断已成功的文件安装）。
/// </summary>
public sealed class WriteVersionBranchJsonStep : IInstallStep
{
    public string HandlesType => "WriteVersionBranchJson";

    public void Execute(InstallContext ctx, StepDef step)
    {
        BranchSelection? family = ctx.BranchSelection;
        if (family is null)
        {
            ctx.Logger.Info("未选择测试类型，保留既有版本分支配置（空=全加载）。");
            return;
        }

        string target = PathResolver.ResolveToken(ctx, step.Target ?? $"{{app}}\\{InstallerConstants.VersionBranchFileName}");

        // 产品身份键 = 家族 + 本包变体（§15.3）：currentBranch 写 productKey，应用据此得到独立配置目录/更新分支。
        string productKey = BranchPaths.WithVariant(family.Branch, ctx.IsLicensed);

        // 升级不碰数据（B2）：同产品且启用集合一致时跳过写入；仅换家族或集合变化才覆盖。
        // 展示名不参与比较（服务端/人工只改展示名，不影响裁剪，也不应触发重写）。
        if (SidecarComparer.BranchMatches(target, productKey, family))
        {
            ctx.Logger.Info($"{step.DisplayName}：分支配置未变化，跳过写入（{target}）。");
            return;
        }

        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // 属性名与主应用 InstallerBranchSelection / VersionBranchSettings 约定一致（camelCase）；
        // 空集合 = 客户端全加载（full 家族即用空集合表达，未来新增模块/硬件自动纳入）。
        // productName 供应用标题栏/闪屏显示中文产品名（带授权变体追加「（授权版）」）；
        // family / licenseGuard 只供应用启动自检（跨端身份不一致时告警），不参与任何决策。
        var payload = new
        {
            currentBranch = productKey,
            currentBranchDisplayName = family.DisplayName,
            productName = ProductNames.Resolve(productKey, family.ProductName),
            enabledModuleIds = family.ModuleIds,
            enabledHardwareIds = family.HardwareIds,
            family = BranchPaths.FamilyOf(productKey),
            licenseGuard = ctx.IsLicensed,
        };
        string json = System.Text.Json.JsonSerializer.Serialize(payload,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

        try
        {
            File.WriteAllText(target, json);
            ctx.Logger.Info($"{step.DisplayName}：{target}（{productKey}/{family.DisplayName}，模块 {family.ModuleIds.Count} 项/硬件 {family.HardwareIds.Count} 项）");
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"写版本分支侧载失败（不阻断安装）：{ex.Message}");
        }
    }
}

/// <summary>
/// CreateShortcut：创建 .lnk 快捷方式（对齐 .iss [Icons]）。
/// programs=开始菜单（勾选 app 即建）；desktop=桌面（受“创建快捷方式”选项控制）。
/// 经 WScript.Shell 后期绑定生成，无需额外程序集引用；失败仅告警不中断安装。
/// 写入路径与 UninstallEngine.DeleteShortcuts 扫描位置一致（Common* 全用户目录）。
/// </summary>
public sealed class CreateShortcutStep : IInstallStep
{
    public string HandlesType => "CreateShortcut";

    public void Execute(InstallContext ctx, StepDef step)
    {
        string targetExe = PathResolver.ResolveToken(ctx, step.Target ?? $"{{app}}\\{InstallerConstants.AppExeName}");
        if (!File.Exists(targetExe))
        {
            ctx.Logger.Warn($"快捷方式目标不存在，跳过：{targetExe}");
            return;
        }

        bool desktop = string.Equals(step.ShortcutLocation, "desktop", StringComparison.OrdinalIgnoreCase);
        if (desktop && !ctx.CreateDesktopShortcut)
        {
            ctx.Logger.Info("跳过（未勾选创建桌面快捷方式）");
            return;
        }

        // 快捷方式名 = 中文产品名（如 绝缘耐压测试），不带分支后缀与 AppFramework 前缀；
        // 步骤里的 shortcutName 仅作可选覆盖（manifest 留空即用产品名）。
        string name = string.IsNullOrWhiteSpace(step.ShortcutName) ? ctx.ProductName : step.ShortcutName!.Trim();
        string dir = desktop
            ? Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs");
        Directory.CreateDirectory(dir);
        string lnkPath = Path.Combine(dir, name + ".lnk");

        // 升级兼容：删除历史命名（旧版 AppFramework.lnk 与带分支的 AppFramework-{branch}.lnk），
        // 避免桌面/开始菜单同时出现多个指向同一安装目录的图标。
        DeleteLegacyShortcuts(ctx, dir, name);

        try
        {
            ShellShortcut.Create(lnkPath, targetExe, Path.GetDirectoryName(targetExe), targetExe + ",0", ctx.ProductName);
            ctx.CreatedShortcuts.Add(lnkPath);
            ctx.Logger.Info($"已创建快捷方式：{lnkPath}");
        }
        catch (Exception ex)
        {
            // 快捷方式创建失败不应推翻已成功的文件安装，仅告警
            ctx.Logger.Warn($"创建快捷方式失败：{lnkPath} :: {ex.Message}");
        }
    }

    /// <summary>
    /// 删除该目录下的旧命名快捷方式：<c>AppFramework.lnk</c>（旧版无分支）与
    /// <c>AppFramework-{productKey}.lnk</c>（上一版带分支/变体后缀）。只删这两个固定名，不碰用户自建图标。
    /// </summary>
    private static void DeleteLegacyShortcuts(InstallContext ctx, string dir, string currentName)
    {
        List<string> legacyNames =
        [
            InstallerConstants.AppName,
            InstallerConstants.AppName + "-" + BranchPaths.Normalize(ctx.ProductKey),
        ];

        foreach (string legacyName in legacyNames)
        {
            if (string.Equals(legacyName, currentName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                string legacyLnk = Path.Combine(dir, legacyName + ".lnk");
                if (File.Exists(legacyLnk)) File.Delete(legacyLnk);
            }
            catch (Exception ex)
            {
                ctx.Logger.Warn($"删除旧版快捷方式失败（不影响本次安装）：{ex.Message}");
            }
        }
    }
}

/// <summary>
/// CreateDirectoryShortcut：在桌面创建指向数据目录的快捷方式（向导可选）。
/// 目标目录 = 自定义存盘路径（已追加「每日测试数据」）或应用默认存盘目录；
/// 目录不存在时先创建，保证双击图标不会报“找不到”。未勾选或建失败仅告警，不阻断安装。
/// </summary>
public sealed class CreateDirectoryShortcutStep : IInstallStep
{
    public string HandlesType => "CreateDirectoryShortcut";

    public void Execute(InstallContext ctx, StepDef step)
    {
        if (!ctx.CreateDataDirectoryShortcut)
        {
            ctx.Logger.Info("跳过（未勾选创建数据目录快捷方式）");
            return;
        }

        string dir = SaveDataPath.ResolveDirectory(ctx);
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"创建数据目录失败，跳过快捷方式（不阻断安装）：{dir} :: {ex.Message}");
            return;
        }

        string name = SaveDataPath.ResolveShortcutName(ctx, dir);
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            Directory.CreateDirectory(desktop);
            string lnkPath = Path.Combine(desktop, name + ".lnk");
            ShellShortcut.Create(lnkPath, dir, dir, description: name);
            ctx.CreatedShortcuts.Add(lnkPath);
            ctx.Logger.Info($"已创建数据目录快捷方式：{lnkPath}");
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"创建数据目录快捷方式失败（不阻断安装）：{name} :: {ex.Message}");
        }
    }
}
