using AppFramework.Installer.Engine;
using AppFramework.Installer.Models;
using AppFramework.Installer.Services;

namespace AppFramework.Installer.Model;

/// <summary>
/// 单次安装/修复/卸载执行的上下文：安装目录、工作(临时)目录、媒体根、已选组件、模式、日志器等。
/// 贯穿引擎与所有步骤实现，避免各处反复解析路径。
/// </summary>
public sealed class InstallContext
{
    public required InstallManifest Manifest { get; init; }
    public required InstallerLogger Logger { get; init; }
    public required CommandLineOptions Options { get; init; }

    /// <summary>{app} 安装根目录（解析后的绝对路径）。</summary>
    public required string InstallDirectory { get; init; }

    /// <summary>引导器 exe 所在目录（media/ 相对它的根）。</summary>
    public required string SourceDirectory { get; init; }

    /// <summary>本次运行的工作/临时目录（解压应用载荷、释放脚本、状态文件落地）。</summary>
    public required string WorkDirectory { get; init; }

    /// <summary>媒体根（同级 media/ 目录）；不存在则为 null，驱动/Python/WPS 步骤将按缺介质处理。</summary>
    public string? MediaRoot { get; init; }

    /// <summary>应用版本号（来自 appsettings，构建期注入，写 ARP DisplayVersion）。</summary>
    public required string Version { get; init; }

    /// <summary>本引导器 exe 绝对路径（ARP ModifyPath/Uninstall 源）。</summary>
    public required string SetupExePath { get; init; }

    /// <summary>安装完成时拷入 {app}\Uninstall 的 exe 副本路径（卸载不依赖介质）。</summary>
    public required string UninstallCopyPath { get; init; }

    /// <summary>本次将安装的组件集合（含必选 app）。</summary>
    public ISet<string> SelectedComponents { get; init; } = new HashSet<string>();

    /// <summary>是否创建桌面快捷方式（对齐 Inno desktopicon 任务；开始菜单快捷方式始终创建）。</summary>
    public bool CreateDesktopShortcut { get; init; } = true;

    /// <summary>是否创建指向存盘目录的桌面快捷方式（勾选后建立或指向自定义存盘路径，见 <see cref="Engine.SaveDataPath"/>）。</summary>
    public bool CreateDataDirectoryShortcut { get; init; } = true;

    /// <summary>安装时选定的「历史记录数据库」目录（写进 {app}\DataLocations.json；null/空=沿用应用默认（{app}\Data\Database）。</summary>
    public string? HistoryDatabaseDirectory { get; init; }

    /// <summary>安装时选定的「存盘文件」目录（写进 {app}\DataLocations.json；null/空=沿用应用默认）。
    /// 非空时已由 <see cref="Engine.SaveDataPath.AppendDailyDataDir"/> 追加「每日测试数据」子目录。</summary>
    public string? SaveFilePath { get; init; }

    /// <summary>
    /// 向导/静默选定的测试家族（软件分支）：写进 {app}\VersionBranch.json（camelCase）供应用首次启动
    /// 种入 VersionBranchSettings；null = 不写（修复/未指定 /FAMILY，保持「空=全加载」既有行为）。
    /// </summary>
    public BranchSelection? BranchSelection { get; init; }

    /// <summary>
    /// 本次操作的产品身份键（= <c>{family}</c> 或 <c>{family}-lic</c>，方案 §15）：默认安装目录、ARP 登记键、
    /// 每用户配置目录、互斥体、快捷方式与更新分支都按它隔离（见 <see cref="Engine.BranchPaths"/>）。
    /// 解析规则：显式家族选择 + 本包变体 &gt; 清单唯一 family &gt; 已装登记 &gt; 默认家族。
    /// 卸载时由 {app}\installed-manifest.json 回读。
    /// </summary>
    public string ProductKey { get; init; } = Engine.BranchPaths.DefaultBranchName;

    /// <summary>本产品所属测试家族（剥掉 <c>-lic</c>）：清单 families / 裁剪 / 离线 media 的判据。</summary>
    public string FamilyId => Engine.BranchPaths.FamilyOf(ProductKey);

    /// <summary>本产品是否带授权变体（<c>{family}-lic</c>）：决定侧载 licenseGuard 与产品名后缀。</summary>
    public bool IsLicensed => Engine.BranchPaths.IsLicensedKey(ProductKey);

    /// <summary>
    /// 本产品对外产品名（快捷方式名、ARP 显示名）：清单 <c>families[].productName</c> 优先，
    /// 其次按 family id 静态回退（见 <see cref="Engine.ProductNames"/>），带授权变体追加「（授权版）」。
    /// 不含 AppFramework 前缀。
    /// </summary>
    public string ProductName
    {
        get
        {
            FamilyDef? family = Manifest.Families.FirstOrDefault(
                f => string.Equals(Engine.BranchPaths.Normalize(f.Id), FamilyId, StringComparison.OrdinalIgnoreCase));
            return Engine.ProductNames.Resolve(ProductKey, family?.ProductName);
        }
    }

    /// <summary>
    /// 卸载时是否保留配置/档案/日志/测试数据（默认 true）。
    /// 取消勾选（/REMOVEDATA）才删 <c>{app}\Data</c> 与当前用户的本地配置；
    /// 系统库（<c>%LocalAppData%\AppFramework\System</c>）任何时候都不删。
    /// </summary>
    public bool KeepUserData { get; init; } = true;

    /// <summary>已安装文件相对路径清单（写入 {app}\installed-manifest.json，供卸载逐条删除）。</summary>
    public List<string> InstalledFiles { get; } = new();

    /// <summary>
    /// 本次安装创建的快捷方式绝对路径（写入 {app}\installed-manifest.json 的 shortcuts）：
    /// 快捷方式名为中文产品名（如 绝缘耐压测试.lnk），卸载按记录删除才能与安装严格对称。
    /// </summary>
    public List<string> CreatedShortcuts { get; } = new();

    /// <summary>
    /// 当前步骤的「步内子进度」回传（0..1）：由 <c>InstallEngine</c> 每步执行前注入、执行后清空。
    /// 支持文件级细粒度的步骤（如批量拷贝应用载荷）借此让进度条在该步内也连续推进，而非整段静止。
    /// 非步骤执行期为 null，调用方需判空。
    /// </summary>
    public System.Action<double>? StepSubProgress { get; set; }

    public bool IsRepair => Options.Mode == RunMode.Repair;
    public bool IsUninstall => Options.Mode == RunMode.Uninstall;

    /// <summary>组件是否被选中（空组件=无条件步长，返回 true）。</summary>
    public bool IsComponentSelected(string? component) =>
        string.IsNullOrEmpty(component) || SelectedComponents.Contains(component);
}
