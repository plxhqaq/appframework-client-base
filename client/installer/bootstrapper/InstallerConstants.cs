using System.IO;

namespace AppFramework.Installer;

/// <summary>
/// 安装器全局契约常量。这些值是从 Inno Setup 方案（AppFramework.iss）逐字继承的外部契约，
/// 一经发布严禁随意修改：AppId 变更会导致升级/修复/卸载无法识别为同一产品；
/// AppMutexName 是主应用单实例互斥体的固定前缀，实际名按安装分支追加后缀
/// （见 <see cref="Engine.BranchPaths.AppMutexNameFor"/>），否则多分支共存时会互相误判实例。
/// </summary>
public static class InstallerConstants
{
    /// <summary>产品唯一身份 GUID（对齐 .iss AppId={{7C2E9A15-...}），亦作 ARP 卸载键后缀。禁止修改。</summary>
    public const string AppId = "{7C2E9A15-4B7D-4F0A-9C6E-1D3A5B7E9F02}";

    /// <summary>不带花括号的 GUID 形式，用于注册表键名。</summary>
    public const string AppIdRaw = "7C2E9A15-4B7D-4F0A-9C6E-1D3A5B7E9F02";

    /// <summary>
    /// 应用单实例互斥体名的固定前缀（<c>{ProcessName}-{AppGuid}</c>，进程名 AppFramework）。
    /// 新版本按安装分支追加后缀（见 <see cref="Engine.BranchPaths.AppMutexNameFor"/>）：不同分支可同机共存；
    /// 本常量同时用于「升级时等待旧版进程」的兼容探测（旧版只持无后缀名）。
    /// </summary>
    public const string AppMutexName = "AppFramework-aeda19cb-0a92-8f77-837e-472dc4a69648";

    public const string AppName = "AppFramework";
    public const string AppPublisher = "AppFramework";
    public const string AppExeName = "AppFramework.exe";

    /// <summary>默认安装根目录名（%ProgramFiles%\AppFramework）。</summary>
    public const string DefaultDirName = "AppFramework";

    // —— Windows 注册表：程序和功能（ARP）卸载键，走 64 位视图 ——
    public const string UninstallKeyPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AppFramework_" + AppIdRaw;

    /// <summary>第三方已装检测遍历的卸载根键（对齐 .iss PythonUninstallKey，HKLM64）。</summary>
    public const string UninstallRootKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    // —— 应用侧运行期产物（卸载仅清这些，第三方驱动/WPS 交各厂商卸载器，对齐 .iss UninstallDelete）——
    public const string InstallerLogFileName = "installer.log";
    public const string InstalledManifestFileName = "installed-manifest.json";
    public const string UninstallDirName = "Uninstall";

    // —— 运行期数据主目录（与客户端 AppPathPlaceholder 的 {app}\Data 布局一致；卸载“保留数据”即指保留它）——
    /// <summary>运行期数据主目录名（{app}\Data）。</summary>
    public const string DataDirName = "Data";
    /// <summary>历史记录库子目录名（Data\Database）。</summary>
    public const string DatabaseDirName = "Database";
    /// <summary>历史 payload 与截图子目录名（Data\History）。</summary>
    public const string HistoryDirName = "History";
    /// <summary>实时存盘子目录名（Data\Payload）。</summary>
    public const string PayloadDirName = "Payload";

    /// <summary>
    /// 存盘总目录名（老程序「每日测试数据」）：自定义存盘路径时固定追加，保证新旧程序总目录名一致。
    /// 追加规则见 <see cref="Engine.SaveDataPath.AppendDailyDataDir"/>（已含则不重复）。
    /// </summary>
    public const string DailyDataDirName = "每日测试数据";
    /// <summary>测试档案子目录名（Data\Profiles）。</summary>
    public const string ProfilesDirName = "Profiles";
    /// <summary>日志（含 Crash）子目录名（Data\Logs）。</summary>
    public const string LogsDirName = "Logs";
    /// <summary>用户资源子目录名（Data\Resources）：头像等可替换资源，卸载随 Data 保留。</summary>
    public const string ResourcesDirName = "Resources";
    /// <summary>Python 算子脚本子目录名（Data\PythonScripts）：载荷内直接落位，程序根不再保留脚本目录。</summary>
    public const string PythonScriptsDirName = "PythonScripts";

    /// <summary>临时文件主目录名（{app}\Temp）：缓存/更新下载/备份暂存，卸载整目录删除。</summary>
    public const string TempDirName = "Temp";

    /// <summary>系统库目录名（%LocalAppData%\AppFramework\System）；全局共用，不按分支隔离。</summary>
    public const string SystemDirName = "System";

    /// <summary>
    /// 每用户配置根按安装分支隔离到 %LocalAppData%\AppFramework\{branch}（见 <see cref="Engine.BranchPaths.LocalConfigRootFor"/>）。
    /// 旧版固定目录 <see cref="Engine.BranchPaths.LegacyLocalConfigRoot"/> 不再写入也不自动删除。
    /// </summary>
    public static string SystemRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppFramework", SystemDirName);

    /// <summary>卸载副本固定文件名（拷入 {app}\Uninstall\）：用户双击它即应卸载，不再显示安装向导。</summary>
    public const string UninstallExeName = "Uninstall.exe";

    /// <summary>
    /// 安装期数据位置侧载文件名（落在 {app}\ 根）：记录安装时选定的「历史记录数据库目录」与「存盘文件目录」，
    /// 供应用首次启动种入用户配置。属性名与主应用 InstallerDataLocations 约定一致（camelCase）。
    /// </summary>
    public const string DataLocationsFileName = "DataLocations.json";

    /// <summary>
    /// 安装期版本分支侧载文件名（落在 {app}\ 根）：记录向导/静默选定的测试家族（软件分支），
    /// 供应用首次启动种入 VersionBranchSettings（装配期裁剪模块/硬件插件）。
    /// 属性名与主应用 InstallerBranchSelection 约定一致（camelCase）。
    /// </summary>
    public const string VersionBranchFileName = "VersionBranch.json";

    /// <summary>内嵌资源逻辑名（见 csproj LogicalName）。</summary>
    public const string ManifestResourceName = "components.manifest.json";
    public const string PayloadResourceName = "payload.app.zip";
}
