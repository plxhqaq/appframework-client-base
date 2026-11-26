using System.Security.Cryptography;

namespace AppFramework.Updater.Engine;

/// <summary>路径防护与文件哈希工具（更新器本地实现，与服务端/客户端约定对齐）。</summary>
internal static class PathGuard
{
    /// <summary>
    /// 把清单里的相对路径安全拼到基目录下：拒绝绝对路径与 <c>..</c> 越界（zip-slip / 路径穿越防护）。
    /// 返回规范化后的绝对路径；越界或非法则抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    public static string CombineSafe(string baseDir, string relativePath)
    {
        string normalized = relativePath.Replace('\\', '/').Trim();
        if (normalized.Length == 0
            || Path.IsPathRooted(normalized)
            || normalized.Contains(":\\", StringComparison.Ordinal)
            || normalized.StartsWith('/'))
        {
            throw new InvalidOperationException($"非法相对路径（疑似穿越）：{relativePath}");
        }

        string fullBase = Path.GetFullPath(baseDir);
        if (!fullBase.EndsWith(Path.DirectorySeparatorChar))
        {
            fullBase += Path.DirectorySeparatorChar;
        }

        string candidate = Path.GetFullPath(
            Path.Combine(fullBase, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"路径越出基目录（疑似穿越）：{relativePath} → {candidate}");
        }
        return candidate;
    }
}

/// <summary>SHA256 文件哈希工具（十六进制小写，与服务端 <c>FileStorage</c> / 清单口径一致）。</summary>
internal static class HashUtil
{
    public static string Sha256File(string path)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using FileStream fs = File.OpenRead(path);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>文件存在且哈希与期望（十六进制串，大小写/空白无关）一致。</summary>
    public static bool MatchesFile(string path, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || !File.Exists(path))
        {
            return false;
        }
        try
        {
            return string.Equals(Sha256File(path), expectedHex.Trim().ToLowerInvariant(), StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }
}
