using System.IO;
using System.Reflection;
using System.Text.Json;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;
using Microsoft.Win32;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 安装/修复/卸载编排入口：组装 <see cref="InstallContext"/>（版本、路径、媒体根、组件集合），
/// 供向导 UI 与静默路径共用。集中路径/版本/已装位置的解析，避免 UI 与引擎重复逻辑。
/// </summary>
public sealed class SetupRunner
{
    public InstallManifest Manifest { get; }
    public InstallerLogger Logger { get; }
    public CommandLineOptions Options { get; }

    private readonly InstallEngine _installEngine = new();
    private readonly UninstallEngine _uninstallEngine = new();

    public SetupRunner(InstallManifest manifest, InstallerLogger logger, CommandLineOptions options)
    {
        Manifest = manifest;
        Logger = logger;
        Options = options;
        IsLicensedPackage = ResolvePackageVariant();

        // 启动日志一行交代「本包是哪个产品」：现场排错时不必再去翻 VERSIONINFO。
        Logger.Info($"产品身份：{ProductVariant.Describe()}；本次 productKey 基准={DefaultProductKey}");
    }

    /// <summary>
    /// 本安装包是否带授权变体（方案 §15.3）：以包内内嵌清单为准，dev 构建才看 <c>/LICENSEGUARD</c>。
    /// 两者冲突时以包内为准并记日志（包是构建期事实，命令行也不能把它变成另一个产品）。
    /// </summary>
    public bool IsLicensedPackage { get; }

    /// <summary>
    /// 本包默认的测试家族（未选家族时的基准）：包内清单 family &gt; 清单唯一 family &gt; full。
    /// 注意这是**家族**，不含 <c>-lic</c>（产品身份键由 <see cref="ResolveProductKey"/> 合成）。
    /// </summary>
    public string ResolveDefaultFamily()
    {
        if (!string.IsNullOrWhiteSpace(ProductVariant.Family))
            return BranchPaths.Normalize(ProductVariant.Family);

        if (Manifest.Families.Count == 1 && !string.IsNullOrWhiteSpace(Manifest.Families[0].Id))
            return BranchPaths.Normalize(Manifest.Families[0].Id);

        return BranchPaths.DefaultBranchName;
    }

    /// <summary>本包默认的产品身份键（= 默认家族 + 本包变体），向导预填与「本产品是否已装」探测用它。</summary>
    public string DefaultProductKey => BranchPaths.WithVariant(ResolveDefaultFamily(), IsLicensedPackage);

    /// <summary>
    /// 解析本次安装的产品身份键（方案 §15.3，决定安装目录/ARP 键/配置目录/互斥体/更新分支）：
    /// 先定家族（显式选择 &gt; 清单唯一 family &gt; 旧版固定 ARP 记录 &gt; 默认家族），再拼接本包变体后缀。
    /// </summary>
    public string ResolveProductKey(BranchSelection? resolvedSelection)
    {
        string family;
        if (resolvedSelection is not null && !string.IsNullOrWhiteSpace(resolvedSelection.Branch))
            family = BranchPaths.FamilyOf(resolvedSelection.Branch);
        else if (Manifest.Families.Count == 1 && !string.IsNullOrWhiteSpace(Manifest.Families[0].Id))
            family = BranchPaths.Normalize(Manifest.Families[0].Id);
        else
        {
            string? legacyBranch = RegistryService.ReadRegisteredBranch(InstallerConstants.UninstallKeyPath);
            family = string.IsNullOrWhiteSpace(legacyBranch)
                ? ResolveDefaultFamily()
                : BranchPaths.FamilyOf(legacyBranch);
        }

        return BranchPaths.WithVariant(family, IsLicensedPackage);
    }

    private bool ResolvePackageVariant()
    {
        if (!ProductVariant.HasEmbeddedVariant)
        {
            // dev 构建（dotnet build 引导器）：没有内嵌清单，只能听命令行的（缺省 = 不带授权）
            return Options.LicenseGuard ?? false;
        }

        if (Options.LicenseGuard is bool cli && cli != ProductVariant.Licensed)
        {
            Logger.Warn($"/LICENSEGUARD={(cli ? 1 : 0)} 与本安装包内嵌变体（{(ProductVariant.Licensed ? 1 : 0)}）冲突："
                        + $"以包内为准（本包是 {(ProductVariant.Licensed ? "带授权" : "不带授权")} 产品，方案 §15.3）。");
        }

        return ProductVariant.Licensed;
    }

    /// <summary>应用版本：读引导器程序集的 InformationalVersion（构建期注入 appsettings 版本）。</summary>
    public static string GetVersion()
    {
        var info = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+'); // 去掉源链接后缀
            return plus > 0 ? info.Substring(0, plus) : info;
        }
        return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
    }

    /// <summary>已装位置（任一分支）；未装返回 null。仅用于卸载入口定位，按分支查询请用带参重载。</summary>
    public static string? ReadInstalledLocation()
    {
        string? keyPath = RegistryService.FindAnyInstalledKeyPath();
        return keyPath is null ? null : RegistryService.ReadInstallLocation(keyPath);
    }

    /// <summary>指定分支的已装位置（新键优先，旧版固定键按 recorded branch 兼容）；未装返回 null。</summary>
    public static string? ReadInstalledLocation(string? branch)
    {
        string? keyPath = RegistryService.FindInstalledKeyPath(branch);
        return keyPath is null ? null : RegistryService.ReadInstallLocation(keyPath);
    }

    /// <summary>是否已安装（任一分支的 ARP 登记存在且安装目录实际存在）。卸载/修复入口防护用。</summary>
    public static bool IsInstalled()
    {
        string? keyPath = RegistryService.FindAnyInstalledKeyPath();
        if (keyPath is null) return false;

        string? loc = RegistryService.ReadInstallLocation(keyPath);
        // 无 InstallLocation 记录时只要已登记仍视为已装（早期登记可能缺字段）。
        return string.IsNullOrWhiteSpace(loc) || Directory.Exists(loc!);
    }

    /// <summary>
    /// 默认安装目录：<c>%ProgramFiles%\AppFramework\{productKey}</c>。
    /// 本产品已装则沿用其实际位置（升级/修复不迁移目录，旧版无分支层的安装继续原地升级）；
    /// 未装则按 productKey 新建一层，使不同产品（含授权/不带授权变体）的默认安装互不覆盖。
    /// </summary>
    public static string ResolveDefaultInstallDir(string? productKey)
    {
        string? installed = ReadInstalledLocation(productKey);
        if (!string.IsNullOrWhiteSpace(installed) && Directory.Exists(installed))
            return installed!;

        return BranchPaths.DefaultInstallDirFor(productKey);
    }

    /// <summary>
    /// 读回上次安装写下的 {installLoc}\DataLocations.json（供向导预填）：
    /// <paramref name="preferredBranch"/> 已知时只看本分支的已装位置；未知（full 包含多 family）时取任一已装。
    /// 已装且已有侧载→返回其历史库目录/存盘目录；否则返回 (null, null)。解析失败不抛。
    /// 分支隔离（防覆盖安装）：目标分支明确（裁剪包唯一 family）时，绝不采纳别分支的数据目录。
    /// </summary>
    public static (string? HistoryDatabaseDirectory, string? SaveFilePath) ReadExistingDataLocations(string? preferredBranch = null)
    {
        string? loc = ResolveInstalledLocationForTarget(preferredBranch);
        if (string.IsNullOrWhiteSpace(loc)) return (null, null);
        string file = Path.Combine(loc!, InstallerConstants.DataLocationsFileName);
        if (!File.Exists(file)) return (null, null);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            string? db = doc.RootElement.TryGetProperty("historyDatabaseDirectory", out JsonElement d) ? d.GetString() : null;
            string? sv = doc.RootElement.TryGetProperty("saveFilePath", out JsonElement s) ? s.GetString() : null;
            return (db, sv);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>
    /// 读回上次安装写下的 {installLoc}\VersionBranch.json 的 currentBranch（= productKey，如 <c>full-lic</c>），
    /// 供向导预选：避免升级/重装把现场已固化的软件分支改掉。
    /// <paramref name="preferredProductKey"/> 已知时只看本产品的已装位置，否则取任一已装。
    /// 已装且有侧载→返回 productKey；否则 null。解析失败不抛。
    /// 产品隔离（防覆盖安装）：目标 productKey 明确且不匹配时返回 null（本产品视为未装）。
    /// </summary>
    public static string? ReadExistingBranchId(string? preferredProductKey = null)
    {
        string? loc = ResolveInstalledLocationForTarget(preferredProductKey);
        if (string.IsNullOrWhiteSpace(loc)) return null;
        string file = Path.Combine(loc!, InstallerConstants.VersionBranchFileName);
        if (!File.Exists(file)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.TryGetProperty("currentBranch", out JsonElement b) ? b.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 本包目标产品身份的安全已装定位（向导预填安装目录/数据/分支的唯一口径）：
    /// <list type="bullet">
    /// <item>先查本 productKey 已装位置（<see cref="ReadInstalledLocation(string?)"/>），命中即返回；</item>
    /// <item>目标家族不明确（full 多 family 包，含 <c>full-lic</c>）时保留旧的「任一已装」回退，兼容升级旧版/服务端自定义分支；
    /// 但**不跨变体**：任一已装记录的变体与自己不同（如不带授权）时返回 null，
    /// 否则会把带授权版装进不带授权版的目录（§15.6「跨变体互不影响」）。</item>
    /// <item>目标家族明确（裁剪包唯一 family）但本产品未装时，只有当任一已装的记录分支
    /// (<see cref="BranchPaths.ReadRecordedBranch"/>) 与目标 productKey 一致才采纳，否则返回 null——
    /// 从而绝不把别产品的安装目录当作默认位置，防止覆盖安装。</item>
    /// </list>
    /// </summary>
    private static string? ResolveInstalledLocationForTarget(string? preferredProductKey)
    {
        string? own = ReadInstalledLocation(preferredProductKey);
        if (!string.IsNullOrWhiteSpace(own)) return own;

        // 目标家族是否为具体 family（非 full / 非空）：full 多 family 包需保留任一已装回退
        bool targetIsSpecific = !string.IsNullOrWhiteSpace(preferredProductKey)
            && !string.Equals(BranchPaths.FamilyOf(preferredProductKey), BranchPaths.DefaultBranchName, StringComparison.OrdinalIgnoreCase);
        if (!targetIsSpecific)
        {
            string? anyInstalled = ReadInstalledLocation();
            if (string.IsNullOrWhiteSpace(anyInstalled)) return null;

            // 变体隔离：不跨「带授权 / 不带授权」采纳已装位置
            string? recordedAny = BranchPaths.ReadRecordedBranch(anyInstalled!);
            bool variantMismatch = !string.IsNullOrWhiteSpace(recordedAny)
                && BranchPaths.IsLicensedKey(recordedAny) != BranchPaths.IsLicensedKey(preferredProductKey);
            return variantMismatch ? null : anyInstalled;
        }

        // 目标家族明确：任一已装只有记录分支与目标 productKey 一致才采纳，否则视为本产品未装
        string? any = ReadInstalledLocation();
        if (string.IsNullOrWhiteSpace(any)) return null;
        string? recorded = BranchPaths.ReadRecordedBranch(any!);
        return string.Equals(BranchPaths.Normalize(recorded), BranchPaths.Normalize(preferredProductKey), StringComparison.OrdinalIgnoreCase)
            ? any
            : null;
    }

    /// <summary>
    /// 组装上下文。<paramref name="selectedComponents"/> 为空时按 /COMPONENTS /LOADINF / 继承 / 清单默认解析。
    /// <paramref name="uiInstallDirectory"/> 为向导用户选择的目录（优先级低于命令行 /DIR，高于默认/已装位置）；
    /// 修复/静默传 null 则沿用已装位置。null 时桌面快捷方式默认创建。
    /// <paramref name="saveFilePath"/> 非空时自动追加「每日测试数据」子目录（已含不重复）；
    /// <paramref name="createDataDirectoryShortcut"/> 为数据目录桌面快捷方式选项，null 时默认创建。
    /// <paramref name="branchSelection"/> 为向导选定的测试家族（软件分支）；null 时按 /FAMILY= /LOADINF 的 Family= 解析。
    /// <paramref name="keepUserData"/> 为卸载时是否保留数据；null 时取命令行（默认保留，/REMOVEDATA 才删）。
    /// </summary>
    public InstallContext BuildContext(System.Collections.Generic.IEnumerable<string>? selectedComponents = null,
        string? uiInstallDirectory = null, bool? createDesktopShortcut = null,
        bool? createDataDirectoryShortcut = null,
        string? historyDatabaseDirectory = null, string? saveFilePath = null,
        BranchSelection? branchSelection = null, bool? keepUserData = null)
    {
        // 先定产品身份键（family + 本包变体），再算默认安装目录：默认目录带 productKey 层
        // （%ProgramFiles%\AppFramework\{productKey}），ARP 登记/每用户配置/互斥体/快捷方式也全部按它隔离。
        BranchSelection? family = ResolveBranchSelection(branchSelection);

        // 卸载/修复入口通常在 {app}\Uninstall 下：直接从进程路径上推安装根最可靠
        // （同机多产品共存时「任一登记」可能指向另一个产品），并以该目录清单记录的 productKey 为准。
        string? installedTarget = Options.Mode is RunMode.Uninstall or RunMode.Repair
            ? TryResolveInstallDirFromUninstallCopy()
            : null;
        string productKey = installedTarget is not null
            ? BranchPaths.Normalize(BranchPaths.ReadRecordedBranch(installedTarget) ?? ResolveProductKey(family))
            : ResolveProductKey(family);

        string processPath = Environment.ProcessPath ?? Options.InstallDirectory ?? "AppFramework-Setup.exe";
        string sourceDir = Path.GetDirectoryName(processPath) ?? Directory.GetCurrentDirectory();
        // 优先级：命令行 /DIR > 卸载/修复副本所在安装根 > 向导选择 > 默认/已装位置。
        string installDir = Options.InstallDirectory
            ?? installedTarget
            ?? (!string.IsNullOrWhiteSpace(uiInstallDirectory) ? uiInstallDirectory! : ResolveDefaultInstallDir(productKey));

        string mediaRoot = Path.Combine(sourceDir, "media");
        string? media = Directory.Exists(mediaRoot) ? mediaRoot : (Directory.Exists(InstallerMediaHint(sourceDir)) ? InstallerMediaHint(sourceDir) : null);

        string workDir = Path.Combine(Path.GetTempPath(), "AppFramework-Setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        // 卸载副本固定命名 Uninstall.exe（而非沿用 Setup-*.exe）：使 {app}\Uninstall\Uninstall.exe 语义明确，双击即卸载。
        string uninstallCopy = Path.Combine(installDir, InstallerConstants.UninstallDirName, InstallerConstants.UninstallExeName);

        bool isUpgrade = RegistryService.IsRegistered(productKey);
        var selected = selectedComponents is not null
            ? new System.Collections.Generic.HashSet<string>(selectedComponents, StringComparer.OrdinalIgnoreCase)
            : ComponentSelectionInf.ResolveSelected(Options, Manifest, isUpgrade, productKey);

        // 必选恒含
        foreach (var c in Manifest.Components)
            if (c.Fixed) selected.Add(c.Id);

        return new InstallContext
        {
            Manifest = Manifest,
            Logger = Logger,
            Options = Options,
            InstallDirectory = installDir,
            SourceDirectory = sourceDir,
            WorkDirectory = workDir,
            MediaRoot = media,
            Version = GetVersion(),
            SetupExePath = processPath,
            UninstallCopyPath = uninstallCopy,
            SelectedComponents = selected,
            CreateDesktopShortcut = createDesktopShortcut ?? true,
            CreateDataDirectoryShortcut = createDataDirectoryShortcut ?? true,
            HistoryDatabaseDirectory = historyDatabaseDirectory,
            SaveFilePath = SaveDataPath.AppendDailyDataDir(saveFilePath),
            BranchSelection = family,
            ProductKey = productKey,
            KeepUserData = keepUserData ?? Options.KeepUserData,
        };
    }

    /// <summary>
    /// 解析本次安装要写的测试家族（软件分支）：向导显式传入 &gt; 命令行 /FAMILY= &gt; /LOADINF 记忆的 Family=；
    /// 均无则 null（不写侧载，保持「空=全加载」）。未知名仅告警不中断，绝不因分支配置阻断安装。
    /// </summary>
    private BranchSelection? ResolveBranchSelection(BranchSelection? explicitSelection)
    {
        if (explicitSelection is not null) return explicitSelection;

        string? familyId = Options.FamilyId;
        if (string.IsNullOrWhiteSpace(familyId) && Options.LoadInfPath is not null && File.Exists(Options.LoadInfPath))
            familyId = ComponentSelectionInf.LoadFamily(Options.LoadInfPath);
        if (string.IsNullOrWhiteSpace(familyId)) return null;

        // /FAMILY= 只接受家族：带 -lic 的是产品身份键（由本包变体决定），宽容纠偏并记日志
        // （旧现场脚本可能把 productKey 当 family 传，不能因此让安装静默变回 full 全加载）。
        if (BranchPaths.IsLicensedKey(familyId))
        {
            string stripped = BranchPaths.FamilyOf(familyId);
            Logger.Warn($"/FAMILY={familyId} 不是测试家族（-lic 后缀属于产品身份键，由安装包内嵌变体决定）："
                        + $"按 family={stripped} 处理。");
            familyId = stripped;
        }

        FamilyDef? def = Manifest.Families.FirstOrDefault(f =>
            string.Equals(f.Id, familyId, StringComparison.OrdinalIgnoreCase));
        if (def is null)
        {
            Logger.Warn($"未知测试家族 /FAMILY={familyId}（清单 families 中无此 Id），不写版本分支配置。");
            return null;
        }

        Logger.Info($"测试家族：/FAMILY={def.Id}（{def.Label}）→ 将写入版本分支侧载。");
        return def.ToSelection();
    }

    private static string InstallerMediaHint(string sourceDir) => Path.Combine(sourceDir, "media");

    /// <summary>
    /// 当前进程是否从 <c>{app}\Uninstall\Uninstall.exe</c> 启动：是则返回 <c>{app}</c> 安装根，否则 null。
    /// 卸载不依赖注册表也能定位自己的安装目录（避免同机多分支时误删另一个分支）。
    /// </summary>
    private static string? TryResolveInstallDirFromUninstallCopy()
    {
        try
        {
            string? proc = Environment.ProcessPath;
            string? dir = string.IsNullOrEmpty(proc) ? null : Path.GetDirectoryName(proc);
            if (dir is null
                || !string.Equals(Path.GetFileName(dir), InstallerConstants.UninstallDirName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string? appRoot = Path.GetDirectoryName(dir);
            return appRoot is not null && File.Exists(Path.Combine(appRoot, InstallerConstants.AppExeName))
                ? appRoot
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>安装/修复（后台线程 + 进度 + 取消）。异常向上传播由调用方呈现。</summary>
    public Task RunInstallAsync(InstallContext ctx, IProgress<InstallProgress>? progress, CancellationToken ct)
        => Task.Run(() => _installEngine.Run(ctx, progress, ct), ct);

    /// <summary>卸载。</summary>
    public Task RunUninstallAsync(InstallContext ctx, IProgress<InstallProgress>? progress, CancellationToken ct)
        => Task.Run(() => _uninstallEngine.Run(ctx, progress, ct), ct);

    /// <summary>清理本次工作目录（解压暂存等），失败忽略。</summary>
    public static void CleanupWork(InstallContext ctx)
    {
        try { if (Directory.Exists(ctx.WorkDirectory)) Directory.Delete(ctx.WorkDirectory, true); }
        catch { }
    }
}
