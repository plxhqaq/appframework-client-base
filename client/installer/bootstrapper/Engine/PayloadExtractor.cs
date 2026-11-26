using System.IO;
using System.IO.Compression;
using System.Reflection;
using AppFramework.Installer.Model;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 应用主体载荷解压器：把内嵌 payload.app.zip 流式解压到 {work}\payload。
/// 仅当勾选 app 组件（首装/升级/修复）时才调用，避免更新场景无谓展开。
/// 缺内嵌载荷（dev 构建或纯驱动补装）时不抛致命错，交由 CopyFiles 步骤按「无载荷」处理。
/// </summary>
public static class PayloadExtractor
{
    /// <summary>解压进度：已完成条目数 / 总条目数（0..1）。</summary>
    public static void ExtractAppPayload(InstallContext ctx, IProgress<double>? progress)
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        using Stream? res = asm.GetManifestResourceStream(InstallerConstants.PayloadResourceName);
        if (res is null)
        {
            ctx.Logger.Warn("未找到内嵌应用载荷 payload.app.zip：本次仅执行驱动/Python/工具步骤（或纯修复无应用文件可拷）。");
            return;
        }

        string payloadDir = Path.Combine(ctx.WorkDirectory, "payload");
        Directory.CreateDirectory(payloadDir);

        using var archive = new ZipArchive(res, ZipArchiveMode.Read);
        int total = archive.Entries.Count;
        ctx.Logger.Info($"开始解压应用载荷：{total} 个条目 → {payloadDir}");

        int done = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            // 目录条目（名以 / 结尾）跳过，CreateEntryFromFile 写文件时自动建目录
            if (string.IsNullOrEmpty(entry.Name))
            {
                progress?.Report(++done / (double)Math.Max(total, 1));
                continue;
            }

            string destPath = Path.Combine(payloadDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
            // 防路径穿越（zip-slip）
            string fullDest = Path.GetFullPath(destPath);
            if (!fullDest.StartsWith(Path.GetFullPath(payloadDir), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"载荷条目路径非法（疑似 zip-slip）：{entry.FullName}");

            string? destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            using (Stream src = entry.Open())
            using (Stream dst = File.Create(fullDest))
            {
                src.CopyTo(dst);
            }

            progress?.Report(++done / (double)Math.Max(total, 1));
        }

        ctx.Logger.Info("应用载荷解压完成。");
    }
}
