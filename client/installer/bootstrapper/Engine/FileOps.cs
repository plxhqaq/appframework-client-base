using System.IO;
using AppFramework.Installer.Model;

namespace AppFramework.Installer.Engine;

/// <summary>文件复制辅助：备份将被覆盖的旧文件、逐条记录已装相对路径（供卸载精确清理）。</summary>
public static class FileOps
{
    /// <summary>
    /// 递归复制目录（对齐 [Files] recursesubdirs）。覆盖前把旧文件移到 backupDir 同相对路径。
    /// <paramref name="onProgress"/> 传 (已完成文件数, 总文件数)：按约百分之一节流回报，供上层驱动进度条连续推进（避免逐文件刷屏 UI）。
    /// </summary>
    public static void CopyDirectory(InstallContext ctx, string sourceDir, string targetDir, string backupDir, List<string> installedRel, Action<int, int>? onProgress = null)
    {
        string[] files = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
        int total = files.Length;
        int done = 0;
        int batch = Math.Max(1, total / 100); // 约百分之一回报一次
        foreach (string file in files)
        {
            string rel = Path.GetRelativePath(sourceDir, file);
            CopySingle(ctx, file, Path.Combine(targetDir, rel), backupDir, rel, installedRel);
            done++;
            if (onProgress is not null && (done == total || done % batch == 0))
                onProgress(done, total);
        }
    }

    /// <summary>复制单个文件；targetPath 可为目录（则用源文件名）。</summary>
    public static void CopySingle(InstallContext ctx, string sourceFile, string targetPath, string backupDir, string? relOverride, List<string> installedRel)
    {
        if (Directory.Exists(targetPath) || targetPath.EndsWith(Path.DirectorySeparatorChar))
            targetPath = Path.Combine(targetPath, Path.GetFileName(sourceFile));

        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // 覆盖前备份旧文件（仅文件拷贝阶段回滚用）
        if (File.Exists(targetPath))
        {
            try
            {
                string rel = relOverride ?? Path.GetFileName(targetPath);
                string bak = Path.Combine(backupDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                File.Copy(targetPath, bak, overwrite: true);
            }
            catch (Exception ex)
            {
                ctx.Logger.Warn($"备份旧文件失败（继续覆盖）：{targetPath} :: {ex.Message}");
            }
        }

        File.Copy(sourceFile, targetPath, overwrite: true);

        string relInstalled = relOverride ?? MakeRel(ctx.InstallDirectory, targetPath);
        if (!installedRel.Contains(relInstalled))
            installedRel.Add(relInstalled);
    }

    private static string MakeRel(string root, string full) =>
        Path.GetRelativePath(root, full).Replace('\\', '/');
}
