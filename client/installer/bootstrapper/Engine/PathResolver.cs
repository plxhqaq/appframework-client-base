using System.IO;
using AppFramework.Installer.Model;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 把清单里的路径令牌解析为绝对路径：
/// {app}→安装目录；{work}→本次工作目录；{src}→exe 所在目录；{media}→媒体根。
/// CopyFiles/CopyFile 的 source、RunExe 的 exe 若以 media/ 开头则相对媒体根；
/// 若以 payload/ 开头则相对工作目录（应用载荷解压后的暂存）。
/// </summary>
public static class PathResolver
{
    public static string ResolveToken(InstallContext ctx, string token)
    {
        if (string.IsNullOrEmpty(token)) return token;
        return token
            .Replace("{app}", ctx.InstallDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace("{work}", ctx.WorkDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace("{src}", ctx.SourceDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace("{media}", ctx.MediaRoot ?? Path.Combine(ctx.SourceDirectory, "media"), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解析步骤的「相对来源」路径（media/ 或 payload/ 前缀）为绝对路径。</summary>
    public static string ResolveRelativeSource(InstallContext ctx, string relative)
    {
        if (Path.IsPathRooted(relative)) return relative;

        const string mediaPrefix = "media/";
        const string payloadPrefix = "payload/";

        if (relative.StartsWith(mediaPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string mediaRoot = ctx.MediaRoot ?? Path.Combine(ctx.SourceDirectory, "media");
            return Path.Combine(mediaRoot, relative.Substring(mediaPrefix.Length).Replace('/', Path.DirectorySeparatorChar));
        }
        if (relative.StartsWith(payloadPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string payloadDir = Path.Combine(ctx.WorkDirectory, "payload");
            return Path.Combine(payloadDir, relative.Substring(payloadPrefix.Length).Replace('/', Path.DirectorySeparatorChar));
        }
        // 其余按相对媒体根处理
        string mr = ctx.MediaRoot ?? Path.Combine(ctx.SourceDirectory, "media");
        return Path.Combine(mr, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>媒体根是否存在（决定驱动/Python/WPS 是否可执行）。不存在时调用方按「缺介质」告警处理。</summary>
    public static bool HasMedia(InstallContext ctx) =>
        ctx.MediaRoot is not null && Directory.Exists(ctx.MediaRoot);
}
