using System.IO;
using System.Text.Json;
using AppFramework.Installer.Model;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 卸载引擎：按安装时记录的 {app}\installed-manifest.json 逐条删文件 + 清运行期产物 + 删快捷方式 + 删 ARP 键。
/// 严格对齐 .iss [UninstallDelete] 边界：**只清应用自身文件**，第三方驱动/WPS 交各厂商卸载器。
/// <para>
/// 分支隔离：安装分支以 <c>installed-manifest.json</c> 的 <c>branch</c> 为准，只删本分支的每用户配置
/// （<c>%LocalAppData%\AppFramework\{branch}</c>）与 ARP 登记键；同机其它分支的安装不受影响。
/// 旧版目录 <c>%LocalAppData%\AppFramework\TestFramework</c> 可能仍被旧版本/其它分支使用，不自动删除。
/// </para>
/// <para>
/// 数据保留（需求1）：默认<b>保留</b> <c>{app}\Data</c>（历史库/History/Payload/Profiles/Logs/Resources 头像）
/// 与本分支的每用户配置，供同目录重装自动识别；仅当用户显式取消勾选（或 /REMOVEDATA）时才删这两处。
/// <c>{app}\Temp</c>（缓存/下载/备份暂存）与旧版根目录残留的 PythonScripts/ApiCache/MqttCache 属临时/程序内容，
/// 无论是否保留数据都清掉。
/// 系统库 <c>%LocalAppData%\AppFramework\System</c>（账号/角色/登录设置）<b>任何情况都不删</b>——
/// 它属于 Windows 用户而非安装目录，卸载后重装必须还能登录。
/// </para>
/// </summary>
public sealed class UninstallEngine
{
    public void Run(InstallContext ctx, IProgress<InstallProgress>? progress, System.Threading.CancellationToken ct = default)
    {
        ctx.Logger.Info("=== 卸载开始 ===");
        string appDir = ctx.InstallDirectory;
        int step = 0, total = 5;

        // 产品身份以安装时写入清单的记录为准：同机多产品（含带/不带授权变体）共存时，
        // 不能靠当前 exe/默认目录推断（否则可能删掉另一个产品的配置与 ARP 登记）。
        // 旧清单无该字段时退回上下文解析结果。
        InstalledManifestRecord installed = ReadInstalledManifest(appDir);
        string productKey = BranchPaths.Normalize(installed.Branch ?? ctx.ProductKey);
        ctx.Logger.Info($"卸载产品：{productKey}（产品名：{ctx.ProductName}）；安装目录：{appDir}");

        progress?.Report(new InstallProgress(step++, total, "删除应用文件"));

        // 1) 按已装清单删文件
        foreach (string rel in installed.Files)
        {
            string full = Path.Combine(appDir, rel.Replace('/', Path.DirectorySeparatorChar));
            TryDeleteFile(ctx, full);
        }

        // 2) 清安装期产物（installer.log / installed-manifest / 清单声明的其它文件）。
        //    注意：运行期日志现在都在 {app}\Data\Logs 下，随之受“保留数据”开关控制，不再单独递归删。
        foreach (string dirRel in ctx.Manifest.Uninstall.DeleteDirs)
            TryDeleteDir(ctx, PathResolver.ResolveToken(ctx, dirRel));
        foreach (string fileRel in ctx.Manifest.Uninstall.DeleteFiles)
            TryDeleteFile(ctx, PathResolver.ResolveToken(ctx, fileRel));

        TryDeleteFile(ctx, Path.Combine(appDir, InstallerConstants.InstallerLogFileName));
        // 删除已装清单自身（已据此逐条删完），否则安装目录因残留此文件无法删空
        TryDeleteFile(ctx, Path.Combine(appDir, InstallerConstants.InstalledManifestFileName));

        // 2b) 清临时目录与旧版根目录残留（纯临时/程序内容，不随“保留数据”开关）
        DeleteRuntimeTempArtifacts(ctx, appDir);

        // 3) 数据保留策略：默认保留；取消勾选才删 {app}\Data 与本产品每用户配置；系统库永不删。
        progress?.Report(new InstallProgress(step++, total, ctx.KeepUserData ? "保留用户数据" : "删除用户数据"));
        ApplyUserDataPolicyForBranch(ctx, appDir, productKey);

        // 4) 删快捷方式（按安装时记录；旧清单按名兜底）
        progress?.Report(new InstallProgress(step++, total, "删除快捷方式"));
        DeleteShortcuts(ctx, installed.Shortcuts, productKey);

        // 5) 删本产品的 ARP 卸载登记（旧固定键指向同一安装目录时一并清理）
        progress?.Report(new InstallProgress(step++, total, "移除卸载登记"));
        RegistryService.RemoveUninstallEntry(productKey, appDir);

        // 6) 尽量删空的安装目录与卸载副本（当前进程可能仍占用自身副本，删不掉则留待下次/手工）
        progress?.Report(new InstallProgress(step, total, "清理目录"));
        TryDeleteFile(ctx, ctx.UninstallCopyPath);
        TryDeleteEmptyDir(ctx, Path.Combine(appDir, InstallerConstants.UninstallDirName));
        TryDeleteEmptyDir(ctx, appDir); // 仅当为空时成功；保留数据时自然留下

        ctx.Logger.Info("=== 卸载完成 ===");
    }

    /// <summary>
    /// 清理临时产物：<c>{app}\Temp</c>（缓存/更新下载/备份暂存）与旧版根目录残留的
    /// PythonScripts（已迁入 Data）、ApiCache、MqttCache（纯缓存可再生）。
    /// 独立成测试缝：不依赖安装上下文里的分支/清单，便于单测验证“只删临时内容、不碰 Data”。
    /// </summary>
    internal static void DeleteRuntimeTempArtifacts(InstallContext ctx, string appDir)
    {
        TryDeleteDir(ctx, Path.Combine(appDir, InstallerConstants.TempDirName));
        TryDeleteDir(ctx, Path.Combine(appDir, InstallerConstants.PythonScriptsDirName));
        TryDeleteDir(ctx, Path.Combine(appDir, "ApiCache"));
        TryDeleteDir(ctx, Path.Combine(appDir, "MqttCache"));
    }

    /// <summary>
    /// 按产品身份处理每用户配置（生产入口）：保留（默认）→ 只记日志；
    /// 不保留 → 删 <c>{app}\Data</c>、本产品每用户配置（<c>%LocalAppData%\AppFramework\{productKey}</c>）与两项安装期侧载。
    /// 系统库目录与旧版固定配置目录始终不碰。
    /// </summary>
    internal static void ApplyUserDataPolicyForBranch(InstallContext ctx, string appDir, string? productKey)
    {
        ApplyUserDataPolicyAt(ctx, appDir, BranchPaths.LocalConfigRootFor(productKey));
    }

    /// <summary>
    /// 测试缝重载：显式指定本产品每用户配置根，避免用例触碰真实 <c>%LocalAppData%</c>。
    /// 生产路径按 productKey 推导（<see cref="BranchPaths.LocalConfigRootFor"/>）。
    /// </summary>
    internal static void ApplyUserDataPolicyAt(InstallContext ctx, string appDir, string localConfigRoot)
    {
        ApplyUserDataPolicy(ctx, appDir, localConfigRoot);

        if (Directory.Exists(BranchPaths.LegacyLocalConfigRoot))
            ctx.Logger.Info($"旧版每用户配置目录保留（未自动删除，如需清理请手工删除）：{BranchPaths.LegacyLocalConfigRoot}");
    }

    /// <summary>
    /// 测试缝重载：显式指定每用户配置根，避免用例触碰真实 <c>%LocalAppData%</c>。
    /// </summary>
    internal static void ApplyUserDataPolicy(InstallContext ctx, string appDir, string localConfigRoot)
    {
        string dataRoot = Path.Combine(appDir, InstallerConstants.DataDirName);
        if (ctx.KeepUserData)
        {
            ctx.Logger.Info($"按用户选择保留运行期数据（配置/档案/日志/数据库）：{dataRoot}、{localConfigRoot}");
        }
        else
        {
            TryDeleteDir(ctx, dataRoot);
            TryDeleteDir(ctx, localConfigRoot);
            // 安装期侧载属于配置，一并清掉；应用会按新默认重新生成
            TryDeleteFile(ctx, Path.Combine(appDir, InstallerConstants.DataLocationsFileName));
            TryDeleteFile(ctx, Path.Combine(appDir, InstallerConstants.VersionBranchFileName));
            ctx.Logger.Info("已按用户选择删除运行期数据与本地配置。");
        }

        // 账号库独立于安装目录，显式记一行，避免现场误以为卸载会丢账号
        ctx.Logger.Info($"账号数据保留在系统库（不随卸载删除）：{InstallerConstants.SystemRoot}");
    }

    /// <summary>读 installed-manifest.json 的 files/shortcuts/branch（缺失字段返回 null，与「空数组」区分）。</summary>
    private static InstalledManifestRecord ReadInstalledManifest(string appDir)
    {
        string path = Path.Combine(appDir, InstallerConstants.InstalledManifestFileName);
        if (!File.Exists(path)) return new([], null, null);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            return new(
                ReadStringArray(root, "files") ?? [],
                ReadStringArray(root, "shortcuts"),
                root.TryGetProperty("branch", out JsonElement branch) && branch.ValueKind == JsonValueKind.String
                    ? branch.GetString()
                    : null);
        }
        catch
        {
            return new([], null, null);
        }
    }

    private static List<string>? ReadStringArray(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
            return null;
        return array.EnumerateArray().Select(e => e.GetString() ?? string.Empty)
            .Where(s => !string.IsNullOrEmpty(s)).ToList();
    }

    /// <summary>待清理的四个快捷方式位置（公共/用户的开始菜单与桌面）。</summary>
    private static IEnumerable<string> ShortcutDirectories()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs");
        yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
    }

    /// <summary>
    /// 删快捷方式：新清单严格按安装时记录的绝对路径删（不同产品图标互不干扰）；
    /// 旧清单无 shortcuts 字段时按「中文产品名 + 历史命名（AppFramework-{productKey} / AppFramework）」兜底。
    /// </summary>
    private static void DeleteShortcuts(InstallContext ctx, IReadOnlyList<string>? recorded, string? productKey)
    {
        if (recorded is not null)
        {
            foreach (string path in recorded)
                TryDeleteFile(ctx, path);
            return;
        }

        string productName = BranchPaths.ShortcutNameFor(ctx.ProductName) + ".lnk";
        string branchName = InstallerConstants.AppName + "-" + BranchPaths.Normalize(productKey) + ".lnk";
        string legacyName = InstallerConstants.AppName + ".lnk";
        foreach (string dir in ShortcutDirectories())
        {
            TryDeleteFile(ctx, Path.Combine(dir, productName));
            TryDeleteFile(ctx, Path.Combine(dir, branchName));
            TryDeleteFile(ctx, Path.Combine(dir, legacyName));
        }
    }

    /// <summary>已装清单的三段关键信息；<c>Shortcuts</c>=null 表示旧清单缺该字段。</summary>
    private sealed record InstalledManifestRecord(List<string> Files, List<string>? Shortcuts, string? Branch);

    private static void TryDeleteFile(InstallContext ctx, string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"删除文件失败（占用或权限，留待后续）：{path} :: {ex.Message}");
        }
    }

    /// <summary>递归删目录（仅用于明确要删除的数据目录，如“不保留数据”时的 {app}\Data）。</summary>
    private static void TryDeleteDir(InstallContext ctx, string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"删除目录失败（非空或占用，保留）：{path} :: {ex.Message}");
        }
    }

    /// <summary>
    /// 只删空目录（安装目录收尾用）：绝不能递归，否则会把默认保留的 <c>{app}\Data</c> 一起删掉。
    /// </summary>
    internal static void TryDeleteEmptyDir(InstallContext ctx, string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path, recursive: false);
        }
        catch (Exception ex)
        {
            ctx.Logger.Warn($"删除空目录失败（占用或权限，保留）：{path} :: {ex.Message}");
        }
    }
}
