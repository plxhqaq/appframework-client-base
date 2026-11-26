namespace AppFramework.Installer.Engine;

/// <summary>
/// 经 WScript.Shell 后期绑定创建 .lnk（无需额外程序集引用）。
/// 失败直接抛异常，由调用步骤降级为告警——快捷方式缺失不应推翻已成功的文件安装。
/// </summary>
public static class ShellShortcut
{
    /// <summary>
    /// 创建快捷方式。<paramref name="targetPath"/> 可为 exe 或目录（数据目录快捷方式指向文件夹）。
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void Create(string lnkPath, string targetPath, string? workingDirectory = null,
        string? iconLocation = null, string? description = null)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            throw new InvalidOperationException("系统缺少 WScript.Shell，无法创建快捷方式。");
        }

        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(lnkPath);
        shortcut.TargetPath = targetPath;
        if (!string.IsNullOrEmpty(workingDirectory)) shortcut.WorkingDirectory = workingDirectory;
        if (!string.IsNullOrEmpty(iconLocation)) shortcut.IconLocation = iconLocation;
        if (!string.IsNullOrEmpty(description)) shortcut.Description = description;
        shortcut.Save();
    }
}
