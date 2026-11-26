using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using Platform.Contracts.Documents;
using PlatformDocumentEnvelope = Platform.Contracts.ApiResult<Platform.Contracts.Documents.ClientDocumentManifest>;

namespace AppFramework.Communication.Server;

/// <summary>
/// 客户端文档 REST 客户端（ST-14；迁移 M4 改接平台文档模块）。
/// <para>
/// 与 <see cref="UpdateClient"/>/<see cref="BackupClient"/> 同构：鉴权复用 <see cref="IServerGateway.GetAccessTokenAsync"/>
/// 的 M2M 服务令牌，端点基于 <see cref="IServerGateway.RestBaseUri"/>，离线/失败一律翻译成可判定的结果（不抛给调用/UI）。
/// 清单端点服务端已强制只含 <c>visibility=client</c> 的文档（越权下载返回 403），本层不再重复过滤；
/// 平台的 <see cref="ClientDocumentDto"/> 在这里投影回旧门面 <see cref="DocumentManifestDto"/>，同步层无需感知平台契约。
/// </para>
/// 下载走 <c>ResponseHeadersRead</c> 流式落盘（大 PDF 不进内存），先写 <c>*.pending</c> 临时名交调用方
/// 校验/原子替换；本体不含 hash 比对逻辑（增量判断与原子写入归 App 层同步服务，见 ST-14 §2）。
/// </summary>
public sealed class DocumentClient
{
    private const string Source = "DocumentClient";
    private const string BasePath = "/api/v1/client/documents";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    /// <summary>默认下载用长超时客户端（文档可能较大）；清单查询靠 CancellationToken 收紧。</summary>
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly IServerGateway _gateway;
    private readonly HttpClient _http;

    public DocumentClient(IServerGateway gateway)
        : this(gateway, null)
    {
    }

    /// <summary>测试接缝：注入桩 HttpClient，清单/下载可指向桩响应而不发真实请求。</summary>
    internal DocumentClient(IServerGateway gateway, HttpClient? http)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _http = http ?? Http;
    }

    /// <summary>待用文件名（pending 临时名的基础名）扩展名兜底顺序：Content-Disposition &gt; URL 扩展名 &gt; .bin。</summary>
    private const string FallbackExtension = ".bin";

    /// <summary>文档内远程图片的接收上限（正文内嵌图不该比文档本体还大）。</summary>
    private const int MaxImageBytes = 8 * 1024 * 1024;

    /// <summary>
    /// 增量清单（S9）：<c>GET /api/v1/client/documents/manifest</c>。
    /// 与 <see cref="BackupClient.ListAsync"/> 不同，此处区分“空清单”与“获取失败”——
    /// 失败若退化成空表，同步层会误把全部本地副本判为陈旧并删除。
    /// 平台清单只含 <c>visibility=client</c> 文档，但契约不含分类，投影回旧门面时统一记为
    /// <see cref="DocumentCategory.ClientUsage"/>。
    /// </summary>
    public async Task<DocumentManifestResult> GetManifestAsync(CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null)
        {
            return DocumentManifestResult.Offline();
        }

        try
        {
            string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is null)
            {
                return DocumentManifestResult.Failed("未获取到服务端访问令牌（请检查服务器连接与设备账号）。");
            }

            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, BasePath + "/manifest"));
            ApplyAuth(message, token);

            using HttpResponseMessage resp = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            PlatformDocumentEnvelope? result =
                await resp.Content.ReadFromJsonAsync<PlatformDocumentEnvelope>(Json, cancellationToken).ConfigureAwait(false);
            if (result is not { IsSuccess: true } || result.Data is null)
            {
                return DocumentManifestResult.Failed(result?.Message ?? "服务端返回空结果。");
            }

            return DocumentManifestResult.From(ToManifest(result.Data.Items));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"获取文档清单失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return DocumentManifestResult.Failed(ex.Message);
        }
    }

    /// <summary>
    /// 下载文档本体（<c>GET {id}/download</c>）：流式写入 <paramref name="targetDirectory"/>（临时名 <c>{id:N}.pending{ext}</c>），
    /// 边下边算 SHA256，完成后与清单 <paramref name="expectedSha256"/>（平台响应以 <c>ETag</c> 回哈希，作为兜底来源）比对。
    /// 校验失败/异常/取消都会删除残留并回报 <see cref="DocumentFileResult.Verified"/>=false；
    /// 成功时 <see cref="DocumentFileResult.TempFilePath"/> 为待用文件路径，由调用方原子替换正式名。
    /// </summary>
    /// <param name="documentId">文档 Guid（清单条目）。</param>
    /// <param name="targetDirectory">落地目录（调用方管理的暂存/缓存目录）。</param>
    /// <param name="expectedSha256">期望哈希（清单 content_hash 优先于响应头）；为空则仅以响应头校验。</param>
    /// <param name="progress">下载进度（已下载/总字节，总未知时 -1）。</param>
    public async Task<DocumentFileResult> DownloadFileAsync(
        Guid documentId,
        string targetDirectory,
        string? expectedSha256 = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null || documentId == Guid.Empty)
        {
            return DocumentFileResult.Fail("服务端地址或文档标识无效。");
        }

        string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return DocumentFileResult.Fail("未获取到服务端访问令牌（请检查服务器连接）。");
        }

        Uri url = new(baseUri, $"{BasePath}/{documentId:N}/download");
        string pendingPath = Path.Combine(targetDirectory, $"{documentId:N}.pending");
        Directory.CreateDirectory(targetDirectory);

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyAuth(message, token);

            // ResponseHeadersRead：先拿头（sha256/长度/文件名）再流式体，大文档不进内存
            using HttpResponseMessage resp = await _http
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            // 平台以 ETag="sha256" 回哈希（无 X-Content-Sha256）；清单哈希仍优先
            string? headerSha = GetHeader(resp, "X-Content-Sha256") ?? resp.Headers.ETag?.Tag?.Trim('"');
            long total = resp.Content.Headers.ContentLength ?? -1;

            string ext = ResolveExtension(resp, url);
            string finalPath = Path.Combine(targetDirectory, $"{documentId:N}{ext}");

            await using (Stream content = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var file = new FileStream(pendingPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int read;
                // 边写边算哈希：不必下载完再整文件二读（文档可达数百 MB）
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        sha.AppendData(buffer, 0, read);
                        downloaded += read;
                        progress?.Report(new DownloadProgress(downloaded, total));
                    }
                }

                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            string actualSha = await ComputeSha256Async(pendingPath, cancellationToken).ConfigureAwait(false);
            string? expected = expectedSha256 is { Length: > 0 } e ? e : headerSha;
            bool verified = expected is null || string.Equals(expected, actualSha, StringComparison.OrdinalIgnoreCase);
            if (!verified)
            {
                // 校验不过：副本不可信，删掉残留，交调用方提示（旧副本原样保留）
                TryDelete(pendingPath);
                AppLogger.Warn($"文档 sha256 校验失败：期望 {expected}，实际 {actualSha}", Source, category: LogCategory.External);
                return new DocumentFileResult(false, null, null, expected, actualSha, 0, "文档完整性校验失败（sha256 不匹配），已删除下载文件。");
            }

            // 校验通过后才改用正式缓存名（与清单版本号无关，同 id 覆盖旧内容）
            if (File.Exists(finalPath))
            {
                File.Delete(finalPath);
            }
            File.Move(pendingPath, finalPath);

            return new DocumentFileResult(true, finalPath, ResolveFileName(resp, url, documentId), expected, actualSha,
                total > 0 ? total : new FileInfo(finalPath).Length, null);
        }
        catch (OperationCanceledException)
        {
            TryDelete(pendingPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(pendingPath);
            AppLogger.Error($"文档下载失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return DocumentFileResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 取文档里引用的远程图片（Markdown 正文写了绝对 http/https 地址的情形）：整图进内存但有上限，
    /// 只认 <c>image/*</c> 响应；与网关同主机时补上 M2M 令牌（服务端站内的图也要鉴权）。
    /// 取不到一律返回 null 而不抛——渲染方会给一行“图片未能显示”的占位，不影响正文阅读。
    /// </summary>
    public async Task<byte[]?> GetImageAsync(string src, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!Uri.TryCreate(src, UriKind.Absolute, out Uri? url)
                || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            {
                return null;
            }

            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            Uri? baseUri = _gateway.RestBaseUri;
            if (baseUri is not null && string.Equals(baseUri.Host, url.Host, StringComparison.OrdinalIgnoreCase))
            {
                string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
                if (token is not null)
                {
                    ApplyAuth(message, token);
                }
            }

            using HttpResponseMessage resp = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            string? contentType = resp.Content.Headers.ContentType?.MediaType;
            if (contentType is null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                AppLogger.Warn($"文档图片地址不是图片（{contentType ?? "无 Content-Type"}）：{src}", Source, category: LogCategory.External);
                return null;
            }

            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
            {
                AppLogger.Warn($"文档图片体积不合预期（{bytes.Length} 字节）：{src}", Source, category: LogCategory.External);
                return null;
            }
            return bytes;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 图取不到是常事（离线看文档时正文里有远程图），降级为占位提示，不记错误级日志
            AppLogger.Warn($"获取文档图片失败（{src}）：{ex.Message}", Source, category: LogCategory.External);
            return null;
        }
    }

    /// <summary>平台清单条目投影回旧门面：字段一一对应，分类固定为 ClientUsage（清单本身已限客户端可见）。</summary>
    private static IReadOnlyList<DocumentManifestDto> ToManifest(IReadOnlyList<ClientDocumentDto> items) =>
        [.. items.Select(item => new DocumentManifestDto(
            item.DocumentId,
            DocumentCategory.ClientUsage,
            item.Title,
            item.ApplicableVersion,
            item.UpdatedAt,
            item.SizeBytes,
            item.Sha256))];

    private static void ApplyAuth(HttpRequestMessage message, string token) =>
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static string? GetHeader(HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            return values.FirstOrDefault();
        }
        return resp.Content.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() : null;
    }

    /// <summary>取原始文件名：服务端以 Content-Disposition（attachment; filename=）回原始上传名（含扩展名）。</summary>
    private static string? ResolveFileName(HttpResponseMessage resp, Uri url, Guid documentId)
    {
        string? disposition = resp.Content.Headers.ContentDisposition?.FileName;
        if (disposition is { Length: > 0 })
        {
            return disposition.Trim('"');
        }
        string? fromUrl = Path.GetFileName(url.LocalPath);
        return string.IsNullOrWhiteSpace(fromUrl) ? $"{documentId:N}" : fromUrl;
    }

    /// <summary>缓存文件扩展名：随原始文件名，退化取 URL 扩展名，最后 .bin（保证渲染器可按扩展名判类型）。</summary>
    private static string ResolveExtension(HttpResponseMessage resp, Uri url)
    {
        string? name = resp.Content.Headers.ContentDisposition?.FileName;
        string ext = name is { Length: > 0 } ? Path.GetExtension(name.Trim('"')) : Path.GetExtension(url.LocalPath);
        return string.IsNullOrWhiteSpace(ext) ? FallbackExtension : ext;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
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
            // 删除失败不影响结果，交暂存目录后续统一清理
        }
    }
}

/// <summary>
/// 清单获取结果：区分“成功（含空清单）/ 离线 / 失败”。
/// 失败的语义是“本次不要动本地副本”，调用方不得当空清单处理（防误删）。
/// </summary>
public sealed record DocumentManifestResult
{
    public required bool Success { get; init; }
    public IReadOnlyList<DocumentManifestDto> Items { get; init; } = [];
    public string? ErrorMessage { get; init; }

    public static DocumentManifestResult From(IReadOnlyList<DocumentManifestDto> items) =>
        new() { Success = true, Items = items };

    public static DocumentManifestResult Offline() =>
        new() { Success = false, ErrorMessage = "服务器未连接。" };

    public static DocumentManifestResult Failed(string message) =>
        new() { Success = false, ErrorMessage = message };
}

/// <summary>文档本体下载结果（校验通过时 <see cref="TempFilePath"/> 为可用的最终缓存文件）。</summary>
public sealed record DocumentFileResult(
    bool Verified,
    string? TempFilePath,
    /// <summary>服务端回显的原始文件名（Content-Disposition），用于展示与判类型。</summary>
    string? OriginalFileName,
    string? ExpectedSha256,
    string? ActualSha256,
    long SizeBytes,
    string? ErrorMessage)
{
    public static DocumentFileResult Fail(string message) => new(false, null, null, null, null, 0, message);
}
