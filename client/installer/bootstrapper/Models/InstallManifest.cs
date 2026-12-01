using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Installer.Model;

namespace AppFramework.Installer.Models;

/// <summary>可勾选组件定义（对齐 .iss [Components]，ID 字符串逐字相同以保 /COMPONENTS= 兼容）。</summary>
public sealed class ComponentDef
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    /// <summary>必选（fixed），UI 不允许取消。</summary>
    [JsonPropertyName("fixed")] public bool Fixed { get; set; }
    /// <summary>典型安装(full)默认纳入。</summary>
    [JsonPropertyName("inFull")] public bool InFull { get; set; } = true;
    /// <summary>仅自定义(custom)可选，不在典型安装默认内。</summary>
    [JsonPropertyName("customOnly")] public bool CustomOnly { get; set; }
}

/// <summary>
/// 测试家族定义（向导组件页「测试类型（生成软件分支）」单选的数据源）：
/// 选定后写 {app}\VersionBranch.json，应用首次启动种入 VersionBranchSettings，装配期据此裁剪模块/硬件插件。
/// moduleIds/hardwareIds 为空 = 不裁剪（全加载，与客户端「空=全加载」语义一致；full 家族用空集合保前向兼容）。
/// </summary>
public sealed class FamilyDef
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    /// <summary>
    /// 对外产品名（快捷方式名、ARP 显示名、应用标题栏的取值；不含 AppFramework 前缀）。
    /// 缺省时由 <see cref="Engine.ProductNames"/> 按 family id 静态回退，保证旧清单元该字段也能显示中文名。
    /// </summary>
    [JsonPropertyName("productName")] public string? ProductName { get; set; }
    /// <summary>清单标记的默认家族（向导初始选中；未标记时向导取首个）。</summary>
    [JsonPropertyName("default")] public bool IsDefault { get; set; }
    [JsonPropertyName("moduleIds")] public List<string> ModuleIds { get; set; } = new();
    [JsonPropertyName("hardwareIds")] public List<string> HardwareIds { get; set; } = new();
    /// <summary>选中该家族时预勾选的组件 Id（用户仍可改；空 = 仅必选项）。</summary>
    [JsonPropertyName("recommendedComponents")] public List<string> RecommendedComponents { get; set; } = new();

    /// <summary>生成运行时分支选择（向导选择与静默 /FAMILY= 共用；写 {app}\VersionBranch.json 的数据源）。</summary>
    public BranchSelection ToSelection() => new(
        Id,
        Label,
        ModuleIds,
        HardwareIds,
        Engine.ProductNames.Resolve(Id, ProductName));
}

/// <summary>已装检测规则（对齐 .iss [Code] 各 Need* 判定）。</summary>
public sealed class DetectionDef
{
    /// <summary>UninstallEntry | RegistryKey | RegistryValue | PythonInstalled | NpcapInstalled | FileExists</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
    /// <summary>UninstallEntry 的 DisplayName 模糊片段。</summary>
    [JsonPropertyName("pattern")] public string? Pattern { get; set; }
    /// <summary>注册表根：HKLM（默认走 64 位视图）。</summary>
    [JsonPropertyName("hive")] public string? Hive { get; set; }
    /// <summary>注册表子键路径。</summary>
    [JsonPropertyName("key")] public string? Key { get; set; }
    /// <summary>注册表值名（RegistryValue）。</summary>
    [JsonPropertyName("value")] public string? Value { get; set; }
    /// <summary>文件路径（FileExists，可含 %SYS% 占位）。</summary>
    [JsonPropertyName("path")] public string? Path { get; set; }
}

/// <summary>单个安装步骤定义（对齐 .iss [Files]/[Run]，type 决定引擎分派的执行器）。</summary>
public sealed class StepDef
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    /// <summary>CopyFiles | CopyFile | ExtractZip | RunExe | PythonPackages | WriteRegistry | CreateShortcut</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
    /// <summary>所属组件；null/空 表示无条件执行（如解压、写注册表前置）。</summary>
    [JsonPropertyName("component")] public string? Component { get; set; }
    /// <summary>进度页显示文案（对齐 .iss StatusMsg）。</summary>
    [JsonPropertyName("displayName")] public string DisplayName { get; set; } = string.Empty;

    // —— 文件类 ——
    [JsonPropertyName("source")] public string? Source { get; set; }        // 相对 media/ 或 payload 工作目录
    [JsonPropertyName("target")] public string? Target { get; set; }        // {app} 占位
    [JsonPropertyName("recursive")] public bool Recursive { get; set; }
    /// <summary>
    /// ExtractZip 专用：去掉压缩包内第一层目录（如 platform-tools/adb.exe → adb.exe）。
    /// 用于把官方风格的分层 zip 摊平到目标目录，避免 {app}\adb\platform-tools\adb.exe 这种多套一层。
    /// </summary>
    [JsonPropertyName("stripFirstDirectory")] public bool StripFirstDirectory { get; set; }

    // —— RunExe 类 ——
    [JsonPropertyName("exe")] public string? Exe { get; set; }              // 相对 media/
    [JsonPropertyName("args")] public string? Args { get; set; }
    [JsonPropertyName("successExitCodes")] public int[]? SuccessExitCodes { get; set; }
    [JsonPropertyName("hideWindow")] public bool HideWindow { get; set; }
    /// <summary>
    /// 人工安装步骤（驱动与额外安装包的默认策略）：拉起厂商向导由现场人员逐步点“下一步”完成。
    /// 很多厂商 exe 根本不支持静默（或参数因版本而异），强推参数会得到一个“退出码 0 但驱动没装上”
    /// 的假成功，因此宁可多几次点击也不走参数化。置 true 时执行器：忽略 hideWindow（强制可见）、
    /// 不重定向输出、启动前日志提示“等待人工完成”，退出码非 0 时提示可能是用户取消了向导。
    /// 例外：只有确实支持并已验证静默的安装器才允许留空（如官方 Python 安装器的 /quiet）。
    /// </summary>
    [JsonPropertyName("manual")] public bool Manual { get; set; }

    // —— PythonPackages 类 ——
    [JsonPropertyName("script")] public string? Script { get; set; }        // 相对 media/scripts 或内嵌释放
    [JsonPropertyName("packagesDir")] public string? PackagesDir { get; set; }
    [JsonPropertyName("statusFile")] public string? StatusFile { get; set; }

    // —— CreateShortcut 类 ——
    /// <summary>快捷方式显示名（不含 .lnk）；缺省用 AppName。</summary>
    [JsonPropertyName("shortcutName")] public string? ShortcutName { get; set; }
    /// <summary>快捷方式位置：programs（开始菜单，始终创建）| desktop（桌面，受“创建快捷方式”选项控制）。</summary>
    [JsonPropertyName("shortcutLocation")] public string? ShortcutLocation { get; set; }

    // —— GrantDirectoryWrite 类 ——
    /// <summary>
    /// 需要给普通用户授予写权限的目录令牌列表（如 <c>{app}\Data</c>）；缺省为 {app}\Data。
    /// 权限继承到子目录，保证非管理员运行时也能写历史库/日志/档案/存盘。
    /// </summary>
    [JsonPropertyName("targets")] public string[]? Targets { get; set; }

    // —— 已装检测（有则装前跳过；修复模式一律视为已装而跳过驱动/Python）——
    [JsonPropertyName("detection")] public DetectionDef? Detection { get; set; }
}

/// <summary>卸载边界（对齐 .iss [UninstallDelete]，仅清应用自身运行期产物）。</summary>
public sealed class UninstallDef
{
    [JsonPropertyName("deleteDirs")] public List<string> DeleteDirs { get; set; } = new();
    [JsonPropertyName("deleteFiles")] public List<string> DeleteFiles { get; set; } = new();
}

/// <summary>组件/步骤/检测/卸载 的声明式事实源。新增组件或调驱动顺序只改此 JSON 不碰 C#。</summary>
public sealed class InstallManifest
{
    [JsonPropertyName("components")] public List<ComponentDef> Components { get; set; } = new();
    [JsonPropertyName("families")] public List<FamilyDef> Families { get; set; } = new();
    [JsonPropertyName("steps")] public List<StepDef> Steps { get; set; } = new();
    [JsonPropertyName("uninstall")] public UninstallDef Uninstall { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// 加载清单：优先读 exe 同目录的 components.manifest.json（便于现场不重打包调参），
    /// 回退内嵌资源（保证在线更新单 exe 自带事实源）。
    /// </summary>
    public static InstallManifest Load()
    {
        string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
        string sidecar = exeDir is null
            ? string.Empty
            : Path.Combine(exeDir, "components.manifest.json");

        if (!string.IsNullOrEmpty(sidecar) && File.Exists(sidecar))
        {
            try
            {
                return JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(sidecar), JsonOpts) ?? Embedded();
            }
            catch
            {
                // sidecar 解析失败退回内嵌，绝不因外部文件损坏而中断
            }
        }

        return Embedded();
    }

    private static InstallManifest Embedded()
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        using Stream? s = asm.GetManifestResourceStream(InstallerConstants.ManifestResourceName);
        if (s is null)
            throw new InvalidOperationException($"内嵌清单资源缺失：{InstallerConstants.ManifestResourceName}");
        using var reader = new StreamReader(s);
        string json = reader.ReadToEnd();
        return JsonSerializer.Deserialize<InstallManifest>(json, JsonOpts)
            ?? throw new InvalidOperationException("清单反序列化为空");
    }
}
