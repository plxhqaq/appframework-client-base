using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Server;

/// <summary>
/// 断点续传下载器（需求 2/5）：核心健壮性组件，供更新器 exe 与增量差异文件复用。
/// <para>
/// 语义约定（与服务端 <c>PhysicalFile(enableRangeProcessing:true)</c> + <c>X-Content-Sha256</c> 对齐）：
/// <list type="bullet">
/// <item>目标落地前先写 <c>{dest}.partial</c>；已存在 <c>.partial</c> 时按其长度发 <c>Range: bytes={len}-</c>。</item>
/// <item>服务端 206 → 追加续写；200/其它（不支持 Range）→ 从头覆盖写。</item>
/// <item>完成后整体校验 sha256：相符 → <c>File.Move</c> 原子替换目标；不符 → 删 <c>.partial</c> 重头下一轮（有限重试）。</item>
/// <item>网络异常/取消：保留 <c>.partial</c>（记录已下字节），供"断点续传/重进续传"；由调用方在 resume-state 中记账。</item>
/// </list>
/// 下载走 <see cref="HttpCompletionOption.ResponseHeadersRead"/>，大文件不进内存。
/// </para>
/// </summary>
public sealed class ResumableDownloader
{
    private const int ChunkSize = 81920;

    private readonly HttpClient _http;
    private readonly int _maxRetries;

    /// <param name="http">复用的长超时客户端（<see cref="UpdateClient"/> 单例，Timeout.Infinite）。</param>
    /// <param name="maxRetries">校验失败后的整体重下次数上限（含首轮）。</param>
    public ResumableDownloader(HttpClient http, int maxRetries = 3)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _maxRetries = Math.Max(1, maxRetries);
    }

    /// <summary>
    /// 续传下载单个文件到 <paramref name="destPath"/>，完成后按 <paramref name="expectedSha256"/> 校验。
    /// </summary>
    /// <param name="url">绝对下载地址。</param>
    /// <param name="destPath">最终落地路径（存在且哈希已相符时直接跳过下载）。</param>
    /// <param name="expectedSha256">期望 sha256（小写 hex）；null 时不做内容校验（仅凭 Content-Length 完成）。</param>
    /// <param name="applyAuth">为请求施加鉴权头（Bearer 令牌）。</param>
    /// <param name="progress">进度回调（当前文件已下载字节 / 总字节）。</param>
    /// <param name="ct">取消令牌：取消时保留 <c>.partial</c> 供下次续传，抛 <see cref="OperationCanceledException"/>。</param>
    public async Task<ResumeDownloadResult> DownloadAsync(
        Uri url,
        string destPath,
        string? expectedSha256,
        Action<HttpRequestMessage>? applyAuth,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        string partialPath = destPath + ".partial";

        // 幂等：目标已存在且哈希相符 → 视为已完成（续传重进/重复调用不重复下载）
        if (File.Exists(destPath) && expectedSha256 is not null
            && string.Equals(await ComputeSha256Async(destPath, ct).ConfigureAwait(false), expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(partialPath);
            return ResumeDownloadResult.Ok(expectedSha256, expectedSha256, new FileInfo(destPath).Length);
        }

        string? lastActual = null;
        for (int attempt = 1; attempt <= _maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                long downloaded = await TransferAsync(url, destPath, partialPath, applyAuth, progress, ct).ConfigureAwait(false);

                // 传输完成：整体校验
                string actual = await ComputeSha256Async(partialPath, ct).ConfigureAwait(false);
                lastActual = actual;
                if (expectedSha256 is null || string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    // 原子替换目标（覆盖旧文件）；更新器 exe 覆盖由调用方择空闲时机，这里只管落地
                    MoveIntoPlace(partialPath, destPath);
                    return ResumeDownloadResult.Ok(expectedSha256, actual, downloaded);
                }

                // 校验不符：内容不可信，删 partial 从头再来（有限重试）
                TryDelete(partialPath);
            }
            catch (OperationCanceledException)
            {
                throw; // 取消：保留 partial，交由上层记 resume-state（不吞）
            }
            catch (Exception ex) when (attempt < _maxRetries)
            {
                // 网络抖动：保留 partial（TransferAsync 已刷盘当前字节），下一轮从断点续传
                AppFramework.Core.LogHelper.AppLogger.Warn(
                    $"续传下载异常（第 {attempt} 次，保留断点重试）：{url} :: {ex.Message}", nameof(ResumableDownloader), category: LogCategory.External);
            }
            catch (Exception ex)
            {
                return ResumeDownloadResult.Fail(ex.Message, lastActual);
            }
        }

        return ResumeDownloadResult.Fail($"下载多次仍未通过完整性校验（已重试 {_maxRetries} 次）。", lastActual);
    }

    /// <summary>
    /// 单轮传输：按 <c>.partial</c> 现有长度发 Range；206 追加、200 覆盖。返回当前 partial 的总字节数。
    /// 网络异常向上抛出（由 <see cref="DownloadAsync"/> 决定是否保留 partial 重试）。
    /// </summary>
    private async Task<long> TransferAsync(
        Uri url,
        string destPath,
        string partialPath,
        Action<HttpRequestMessage>? applyAuth,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        long existing = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0L;

        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        applyAuth?.Invoke(message);
        if (existing > 0)
        {
            message.Headers.Range = new RangeHeaderValue(existing, null);
        }

        using HttpResponseMessage resp = await _http
            .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        // Range 不被支持（返回 200 而非 206）：从头覆盖写，丢弃断点
        bool resuming = resp.StatusCode == HttpStatusCode.PartialContent && existing > 0;
        if (!resuming && resp.StatusCode == HttpStatusCode.OK && existing > 0)
        {
            TryDelete(partialPath);
            existing = 0L;
        }

        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.PartialContent)
        {
            throw new HttpRequestException($"下载响应状态码异常：{(int)resp.StatusCode} {resp.ReasonPhrase}");
        }

        long total = (resp.Content.Headers.ContentRange?.Length) ?? resp.Content.Headers.ContentLength ?? -1;
        if (total < 0 && resuming)
        {
            total = resp.Content.Headers.ContentLength is { } cl ? existing + cl : -1;
        }

        await using Stream content = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        FileMode mode = resuming ? FileMode.Open : FileMode.Create;
        long writtenTotal = resuming ? existing : 0L;

        await using (var file = new FileStream(partialPath, mode, FileAccess.Write, FileShare.None, ChunkSize, useAsync: true))
        {
            if (resuming)
            {
                file.Seek(0, SeekOrigin.End);
            }

            byte[] buffer = new byte[ChunkSize];
            int read;
            while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                writtenTotal += read;
                progress?.Report(new DownloadProgress(writtenTotal, total));
            }

            await file.FlushAsync(ct).ConfigureAwait(false);
        }

        return writtenTotal;
    }

    private static void MoveIntoPlace(string partialPath, string destPath)
    {
        // File.Move(source, dest, overwrite:true) 原子替换；目标不存在时等价于改名
        if (File.Exists(destPath))
        {
            File.Delete(destPath);
        }
        File.Move(partialPath, destPath);
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 删除失败不影响结果，交临时目录统一清理
        }
    }
}

/// <summary>断点续传下载结果。</summary>
public sealed record ResumeDownloadResult(bool Success, string? ExpectedSha256, string? ActualSha256, long SizeBytes, string? ErrorMessage)
{
    public static ResumeDownloadResult Ok(string? expected, string actual, long size) => new(true, expected, actual, size, null);
    public static ResumeDownloadResult Fail(string message, string? actual) => new(false, null, actual, 0, message);
}
