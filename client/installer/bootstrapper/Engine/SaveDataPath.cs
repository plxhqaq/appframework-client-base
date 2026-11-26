using System.IO;
using AppFramework.Installer.Model;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 存盘目录约定：自定义存盘路径统一追加老程序沿用的总目录名「每日测试数据」，
/// 让新旧程序同机同布局（老程序出厂默认 <c>D:\每日测试数据</c>）。
/// 向导预览、侧载写入与快捷键目标都经这里，避免三处各算一遍导致路径不一致。
/// </summary>
public static class SaveDataPath
{
    /// <summary>
    /// 追加 <see cref="InstallerConstants.DailyDataDirName"/> 子目录：
    /// 空/空白原样返回（=应用默认存盘目录）；已以该目录名结尾时不重复追加（重装/手选同一目录不会套两层）。
    /// </summary>
    public static string? AppendDailyDataDir(string? saveFilePath)
    {
        if (string.IsNullOrWhiteSpace(saveFilePath))
        {
            return saveFilePath;
        }

        string root = saveFilePath!.Trim();
        // 判尾名时先去掉尾分隔符（D:\data\每日测试数据\ 与带尾斜线的写法视为同一目录）；
        // 盘符根（D:\）去尾后为空名，不会误判，仍走追加分支。
        string trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string leaf = Path.GetFileName(trimmedRoot);
        if (string.Equals(leaf, InstallerConstants.DailyDataDirName, StringComparison.OrdinalIgnoreCase))
        {
            return trimmedRoot;
        }

        return Path.Combine(root, InstallerConstants.DailyDataDirName);
    }

    /// <summary>
    /// 数据目录快捷方式的目标目录：自定义存盘路径优先；
    /// 未自定义时指向应用默认存盘目录（<c>{app}\Data\Payload</c>），保证图标点开总有内容。
    /// </summary>
    public static string ResolveDirectory(InstallContext ctx) =>
        !string.IsNullOrWhiteSpace(ctx.SaveFilePath)
            ? ctx.SaveFilePath!
            : Path.Combine(ctx.InstallDirectory, InstallerConstants.DataDirName, InstallerConstants.PayloadDirName);

    /// <summary>快捷方式显示名：产品名 + 目录名（多分支共存时可区分，卸载按记录精确删除）。</summary>
    public static string ResolveShortcutName(InstallContext ctx, string directory)
    {
        string trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string leaf = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(leaf))
        {
            leaf = InstallerConstants.DailyDataDirName;
        }

        return ctx.ProductName + "-" + leaf;
    }
}
