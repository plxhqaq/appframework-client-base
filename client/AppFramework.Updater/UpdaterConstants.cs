namespace AppFramework.Updater;

/// <summary>
/// 更新器跨端契约常量（与客户端 ViewModel、服务端存储、构建脚本共用字符串约定；
/// 一经发布严禁随意修改，注释显式登记为跨端契约，仿 <c>InstallerConstants</c>）。
/// <para>
/// 目录约定均在安装根 <c>{app}</c> 之下：<c>Temp</c> 为可随时清理的临时区，与持久 <c>Data</c> 严格隔离。
/// 参数名为本体拉起更新器时的命令行契约（见 <see cref="Engine.UpdaterOptions"/>）。
/// </para>
/// </summary>
public static class UpdaterConstants
{
    // ===== 命令行参数名（本体 → 更新器）=====

    public const string ArgTarget = "--target";
    public const string ArgStaged = "--staged";
    public const string ArgManifest = "--manifest";
    public const string ArgWaitPid = "--wait-pid";
    public const string ArgExe = "--exe";
    public const string ArgBranch = "--branch";
    public const string ArgRollback = "--rollback-dir";

    // ===== 目录/文件约定（跨端）=====

    /// <summary>临时区目录名（{app}\Temp）：缓存/更新暂存/备份/日志，与 Data 持久数据隔离，可随时清理。</summary>
    public const string TempDirName = "Temp";

    /// <summary>更新暂存子目录名（{app}\Temp\UpdateStage\{version}）：下载的差异文件 + manifest.json。</summary>
    public const string StageDirName = "UpdateStage";

    /// <summary>换文件回滚子目录名（{app}\Temp\UpdateBackup\{version}）：被替换/删除文件的原状，成功提交后清理。</summary>
    public const string BackupDirName = "UpdateBackup";

    /// <summary>清单文件名（暂存目录内，由客户端随文件下载或复用包内清单）。</summary>
    public const string ManifestFileName = "manifest.json";

    /// <summary>删除清单文件名（暂存目录内，可选）：客户端计算"本地有、目标无"的差异后置入，更新器据此软删。</summary>
    public const string DeleteListFileName = "delete-list.json";

    /// <summary>更新器目录名（{app}\Updater）：本体的换文件阶段绝不碰它（见 <see cref="UpdaterExeRelativePath"/>）。</summary>
    public const string UpdaterDirName = "Updater";

    /// <summary>更新器 exe 相对安装根路径（本体在更新器空闲时替换它，更新器不覆盖自身）。</summary>
    public const string UpdaterExeRelativePath = @"Updater\AppFramework.Updater.exe";

    /// <summary>本体主程序 exe 名（拉起重启目标；参数缺省时在 {app} 下按此名查找）。</summary>
    public const string MainExeName = "AppFramework.exe";

    /// <summary>更新器日志文件名前缀（{app}\Temp\updater-{timestamp}.log）。</summary>
    public const string LogFilePrefix = "updater-";

    /// <summary>
    /// 安装器写入的 <c>{app}</c> 顶层侧载文件名（产品身份 <c>VersionBranch.json</c> / 数据目录
    /// <c>DataLocations.json</c> / 已装清单 <c>installed-manifest.json</c>）：更新器删除阶段绝不删它们。
    /// <para>
    /// 防御性白名单：即使旧客户端把这些误写进 <c>delete-list.json</c>（发布载荷清单不含侧载，旧版差异计算
    /// 会把“本地有/目标无”的侧载当旧文件），也不能删——否则产品身份从 <c>{family}-lic</c> 回退成
    /// <c>{family}</c>，授权版会被就地降级成非授权外观。与客户端 <c>LocalFileIndexService</c> 同名单。
    /// </para>
    /// </summary>
    public static readonly string[] ProtectedSidecarFileNames =
        ["VersionBranch.json", "DataLocations.json", "installed-manifest.json"];

    /// <summary>
    /// 安装器维护的 <c>{app}</c> 顶层目录（如 <c>adb</c>：安装器把 platform-tools.zip 解压摊平到
    /// <c>{app}\adb</c>，供应用 <c>AdbExecutableLocator</c> 探测）：更新器删除阶段绝不删除其下文件。
    /// <para>
    /// 防御性白名单：这些文件不在发布载荷清单里，旧版客户端差异计算会把“本地有/目标无”的 adb 文件
    /// 当旧文件写进 <c>delete-list.json</c> —— 删掉后现场增量更新完 adb 不可用（ADB 设备全部失联）。
    /// 与客户端 <c>LocalFileIndexService.ProtectedDirNames</c> 的安装器目录同口径（跨端契约，字符串就近复制）。
    /// </para>
    /// </summary>
    public static readonly string[] ProtectedSidecarDirNames = ["adb"];

    /// <summary>
    /// 主应用单实例互斥体名前缀（跨端契约，须与 <c>InstallerConstants.AppMutexName</c> / 主应用 App.xaml.cs 一致）。
    /// 实际名按分支追加后缀 <c>-{branch}</c>；本地复制以零引用应用/安装器工程。
    /// </summary>
    public const string AppMutexNamePrefix = "AppFramework-aeda19cb-0a92-8f77-837e-472dc4a69648";

    /// <summary>退出码：全部成功（已换文件并重启）。</summary>
    public const int ExitSuccess = 0;

    /// <summary>退出码：参数非法/预校验失败（未改动目标，交由本体提示重试或回退全量）。</summary>
    public const int ExitInvalid = 2;

    /// <summary>退出码：换文件后落地校验失败、已回滚到原状（拉起旧版应用）。</summary>
    public const int ExitRolledBack = 3;
}
