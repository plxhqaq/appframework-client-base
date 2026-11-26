namespace AppFramework.Installer.Engine;

/// <summary>安装器运行模式（由命令行开关推导，兼容 Inno Setup 词表）。</summary>
public enum RunMode
{
    /// <summary>交互向导（默认）。</summary>
    Interactive,
    /// <summary>静默（有进度条，等价 Inno /SILENT）。</summary>
    Silent,
    /// <summary>完全静默（无 UI，等价 Inno /VERYSILENT）。ST-12 在线更新走此路。</summary>
    VerySilent,
    /// <summary>修复（/REPAIR）：仅重拷应用文件，跳过驱动/Python/工具。</summary>
    Repair,
    /// <summary>卸载（/UNINSTALL）。</summary>
    Uninstall,
}

/// <summary>
/// Inno Setup 命令行开关词表解析器。目标：让 ST-12 的
/// Process.Start(exe, "/SP- /NORESTART /SUPPRESSMSGBOXES") 零改动即可命中本安装器，
/// 并保住现场静默部署 /COMPONENTS= /DIR= /SAVEINF /LOADINF 等既有习惯。
/// 未知开关一律忽略并记日志，绝不抛错（避免在线更新因不可解析参数而中断）。
/// </summary>
public sealed class CommandLineOptions
{
    public RunMode Mode { get; private init; } = RunMode.Interactive;

    /// <summary>/SP- 去启动确认页。</summary>
    public bool SuppressStartPage { get; private init; }
    /// <summary>/NORESTART 不自动重启机器。</summary>
    public bool NoRestart { get; private init; }
    /// <summary>/SUPPRESSMSGBOXES 抑制消息框（静默）。</summary>
    public bool SuppressMsgBoxes { get; private init; }
    /// <summary>/LOG 请求写日志（本安装器恒写 installer.log，此标志仅作兼容记录）。</summary>
    public bool LogRequested { get; private init; }

    /// <summary>/REMOVEDATA 卸载时一并删除运行期数据与本地配置（默认不删）。</summary>
    public bool RemoveUserData { get; private init; }

    /// <summary>卸载是否保留配置/档案/日志/测试数据；默认 true（静默卸载不带参数也保留）。</summary>
    public bool KeepUserData => !RemoveUserData;

    /// <summary>/DIR="..." 显式安装目录；为 null 时按默认或已装位置。</summary>
    public string? InstallDirectory { get; private init; }

    /// <summary>/COMPONENTS="app,drv_c2a4,py" 显式组件集合。</summary>
    public IReadOnlyList<string> Components { get; private init; } = System.Array.Empty<string>();

    /// <summary>是否由命令行显式指定了组件（决定升级时是继承已装组件还是用清单默认）。</summary>
    public bool HasExplicitComponents { get; private init; }

    /// <summary>
    /// /FAMILY="torque|hipot|full" 指定测试家族（写 {app}\VersionBranch.json 的软件分支）；
    /// 未指定=不写（全加载）。只接受**家族**，带 <c>-lic</c> 的产品键会被剥后缀并记日志（§15.3）。
    /// </summary>
    public string? FamilyId { get; private init; }

    /// <summary>
    /// /LICENSEGUARD=1|0 本次是否安装带授权变体（§15.3 静默契约）。
    /// 缺省 null = 按安装包内嵌变体（<see cref="ProductVariant.Licensed"/>）；
    /// 与本包内嵌变体冲突时**以包内为准**并记日志——包是构建期事实，命令行不能把它改成另一个产品。
    /// 仅 dev 构建（无内嵌清单）时才由本开关决定。
    /// </summary>
    public bool? LicenseGuard { get; private init; }

    /// <summary>/SAVEINF="..." 记忆组件选择到 INI。</summary>
    public string? SaveInfPath { get; private init; }
    /// <summary>/LOADINF="..." 从 INI 读取组件选择。</summary>
    public string? LoadInfPath { get; private init; }

    /// <summary>
    /// /SERVERCONFIG="..." 站点服务器连接配置文件（含 API Key，需 ACL 保护）。
    /// 缺省读 Setup.exe 同目录 ServerProvisioning.json；路径仅记录在安装器日志，内容不落日志。
    /// </summary>
    public string? ServerConfigPath { get; private init; }

    /// <summary>交互与否（非静默模式才弹向导）。</summary>
    public bool IsInteractive => Mode == RunMode.Interactive || Mode == RunMode.Repair
        || Mode == RunMode.Uninstall && !SuppressMsgBoxes && !IsSilentFamily;

    /// <summary>是否静默族（Silent/VerySilent，或修复/卸载带静默标志）。</summary>
    public bool IsSilentFamily => Mode is RunMode.Silent or RunMode.VerySilent;

    /// <summary>忽略大小写的开关匹配。</summary>
    private static bool Is(string arg, string name) =>
        string.Equals(arg, name, System.StringComparison.OrdinalIgnoreCase);

    /// <summary>解析 /KEY 或 /KEY=value 形式。</summary>
    private static bool TryValue(string arg, string name, out string value)
    {
        value = string.Empty;
        // name.Length+1 保证 '=' 后至少有一个字符；比较前 name.Length 个字符与 name；确认 arg[name.Length] 是 '='
        if (arg.Length > name.Length + 1 && Is(arg.Substring(0, name.Length), name) && arg[name.Length] == '=')
        {
            value = arg.Substring(name.Length + 1).Trim().Trim('"');
            return true;
        }
        return false;
    }

    public static CommandLineOptions Parse(string[] args)
    {
        string? mode = null;
        bool sp = false, noRestart = false, suppressMsg = false, logReq = false, removeData = false;
        bool verySilent = false, silent = false, repair = false, uninstall = false;
        string? dir = null, saveInf = null, loadInf = null;
        string? components = null, family = null, serverConfig = null;
        bool? licenseGuard = null;

        foreach (string raw in args)
        {
            string arg = raw.Trim();
            if (TryValue(arg, "/DIR", out string v)) dir = v;
            else if (TryValue(arg, "/SAVEINF", out v)) saveInf = v;
            else if (TryValue(arg, "/LOADINF", out v)) loadInf = v;
            else if (TryValue(arg, "/COMPONENTS", out v)) components = v;
            else if (TryValue(arg, "/SERVERCONFIG", out v)) serverConfig = v;
            else if (TryValue(arg, "/FAMILY", out v)) family = v;
            else if (TryValue(arg, "/LICENSEGUARD", out v)) licenseGuard = ParseBool(v);
            else if (Is(arg, "/VERYSILENT") || Is(arg, "/V")) verySilent = true;
            else if (Is(arg, "/SILENT")) silent = true;
            else if (Is(arg, "/NORESTART")) noRestart = true;
            else if (Is(arg, "/SUPPRESSMSGBOXES")) suppressMsg = true;
            else if (Is(arg, "/SP-")) sp = true;
            else if (Is(arg, "/LOG")) logReq = true;
            else if (Is(arg, "/REMOVEDATA")) removeData = true;
            else if (Is(arg, "/REPAIR")) repair = true;
            else if (Is(arg, "/UNINSTALL") || Is(arg, "/UNINSTALLER")) uninstall = true;
            // 未知开关：忽略（不抛错）
        }

        RunMode resolved;
        if (uninstall) resolved = RunMode.Uninstall;
        else if (repair || (components is null && repair)) resolved = RunMode.Repair;
        else if (verySilent) resolved = RunMode.VerySilent;
        else if (silent) resolved = RunMode.Silent;
        else resolved = RunMode.Interactive;

        // /SUPPRESSMSGBOXES 使交互降级为静默（ST-12 拉起即 /SP- /NORESTART /SUPPRESSMSGBOXES，无 /VERYSILENT）
        if (resolved == RunMode.Interactive && suppressMsg)
            resolved = RunMode.Silent;

        string[] comps = string.IsNullOrWhiteSpace(components)
            ? System.Array.Empty<string>()
            : components!.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries);

        _ = mode;
        return new CommandLineOptions
        {
            Mode = resolved,
            SuppressStartPage = sp,
            NoRestart = noRestart,
            SuppressMsgBoxes = suppressMsg,
            LogRequested = logReq,
            RemoveUserData = removeData,
            InstallDirectory = dir,
            Components = comps,
            HasExplicitComponents = comps.Length > 0,
            FamilyId = family,
            LicenseGuard = licenseGuard,
            SaveInfPath = saveInf,
            LoadInfPath = loadInf,
            ServerConfigPath = serverConfig,
        };
    }

    /// <summary>宽容解析布尔值：1/true/yes/on → true，0/false/no/off → false，其它/空 → null（按未指定）。</summary>
    private static bool? ParseBool(string value)
    {
        string v = value.Trim();
        if (v.Equals("1", System.StringComparison.Ordinal)
            || v.Equals("true", System.StringComparison.OrdinalIgnoreCase)
            || v.Equals("yes", System.StringComparison.OrdinalIgnoreCase)
            || v.Equals("on", System.StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (v.Equals("0", System.StringComparison.Ordinal)
            || v.Equals("false", System.StringComparison.OrdinalIgnoreCase)
            || v.Equals("no", System.StringComparison.OrdinalIgnoreCase)
            || v.Equals("off", System.StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }
}
