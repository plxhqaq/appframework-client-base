using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using PlatformBackupListEnvelope = global::Platform.Contracts.ApiResult<global::Platform.Contracts.PageResult<global::Platform.Contracts.Backups.BackupDto>>;
using PlatformBackupUploadEnvelope = global::Platform.Contracts.ApiResult<global::Platform.Contracts.Backups.BackupDto>;

namespace AppFramework.Communication.Server;

/// <summary>
/// 配置/档案备份 REST 客户端（ST-13；迁移 M7 改接平台备份模块）。
/// <para>
/// 与 <see cref="UpdateClient"/> 同构：鉴权复用 <see cref="IServerGateway.GetAccessTokenAsync"/> 的设备级 JWT，
/// 端点基于 <see cref="IServerGateway.RestBaseUri"/>，离线/失败一律翻译成可判定的结果（不抛给调用/UI）。
/// 上传走 <c>POST /api/v1/client/backups</c>（JSON 内联，超 64KB 平台自动转存文件）；
/// 列表走分页端点，本层按 <see cref="PlatformBackupContractAdapter.ListPageSize"/> 翻页拼回完整列表；
/// 备份归属必须是已注册的 <see cref="IServerGateway.ServerInstallationId"/>（平台拒绝未注册安装实例的上传）。
/// </para>
/// 下载（恢复/下发拉取）流式落临时文件并按 <c>X-Content-Sha256</c>（文件载荷退化用 <c>ETag</c>）校验，正文不进内存。
/// 本层不碰 config/档案文件与工位状态——打包与应用都由高层（App 层 <c>BackupCoordinator</c>）负责。
/// </summary>
public sealed class BackupClient
{
    private const string Source = "BackupClient";
    private const string BasePath = PlatformBackupContractAdapter.ClientBackupsPath;

    /// <summary>翻页上限（防御服务端 total 异常导致无限翻页）。</summary>
    private const int MaxListPages = 100;

    /// <summary>schema 版本：客户端自定备份载荷结构版本号（兼容矩阵用，随载荷格式演进）。</summary>
    public const int PayloadSchemaVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    /// <summary>下载用长超时（大备份文件）；上传/列表靠 CancellationToken 收紧。ResponseHeadersRead 让大文件不进内存。</summary>
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly IServerGateway _gateway;
    private readonly HttpClient _http;

    public BackupClient(IServerGateway gateway)
        : this(gateway, null)
    {
    }

    /// <summary>测试接缝：注入桩 HttpClient，上传/列表/下载可指向桩响应而不发真实请求。</summary>
    internal BackupClient(IServerGateway gateway, HttpClient? http)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _http = http ?? Http;
    }

    /// <summary>
    /// 上传一份备份（JSON 内联；大载荷平台自动转文件）。<paramref name="payloadJson"/> 为打包好的载荷正文。
    /// 离线/无令牌/设备未注册/被拒均返回可判定失败结果。
    /// </summary>
    public async Task<BackupUploadResult> UploadAsync(
        BackupPayloadKind kind,
        string name,
        string payloadJson,
        string? moduleId = null,
        CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null)
        {
            return BackupUploadResult.Fail("服务器未连接（无法上传备份）。");
        }

        if (_gateway.ServerInstallationId is not { } installationId)
        {
            return BackupUploadResult.Fail("安装实例尚未在服务端注册，无法上传备份（请等待服务器连接注册完成）");
        }

        try
        {
            string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is null)
            {
                return BackupUploadResult.Fail("未获取到服务端访问令牌（请检查服务器连接与设备账号）。");
            }

            string sha = ComputeSha256(payloadJson);
            var request = PlatformBackupContractAdapter.ToUploadRequest(
                kind,
                name,
                installationId,
                moduleId,
                PayloadSchemaVersion,
                AppInfoStore.Current.Version,
                CurrentBranch,
                payloadJson,
                sha);

            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, BasePath))
            {
                Content = JsonContent.Create(request, options: Json)
            };
            ApplyAuth(message, token);

            using HttpResponseMessage resp = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                throw new HttpRequestException(await DescribeFailureAsync(resp, cancellationToken).ConfigureAwait(false));
            }

            PlatformBackupUploadEnvelope? result =
                await resp.Content.ReadFromJsonAsync<PlatformBackupUploadEnvelope>(Json, cancellationToken).ConfigureAwait(false);
            if (result is not { IsSuccess: true, Data: not null })
            {
                return BackupUploadResult.Fail(result?.Message ?? "服务端返回空结果。");
            }

            BackupDto? mapped = PlatformBackupContractAdapter.ToLegacyDto(result.Data);
            return mapped is null
                ? BackupUploadResult.Fail("服务端返回了无法识别的备份类型。")
                : new BackupUploadResult(true, mapped, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"上传备份失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return BackupUploadResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 备份历史列表（本机设备归属；<paramref name="kind"/> 为空则两类都返回）。离线/失败返回空列表。
    /// </summary>
    public Task<IReadOnlyList<BackupDto>> ListAsync(BackupPayloadKind? kind = null, CancellationToken cancellationToken = default)
        => ListInternalAsync(_gateway.ServerInstallationId, kind, cancellationToken);

    /// <summary>
    /// 备份历史列表（不预设 installationId 过滤——平台返回本分支的设备备份命名空间
    /// <c>device-backups-{channel}</c> 下的全部备份）。
    /// <para>
    /// 供“历史与恢复”页拆分两块列表使用：本安装实例上传 vs 同分支同版本其他安装实例上传；
    /// 客户端拿到后自行按 <see cref="IServerGateway.ServerInstallationId"/> 划分。离线/失败同 <see cref="ListAsync"/> 一律返回空列表。
    /// </para>
    /// </summary>
    public Task<IReadOnlyList<BackupDto>> ListAllVisibleAsync(BackupPayloadKind? kind = null, CancellationToken cancellationToken = default)
        => ListInternalAsync(null, kind, cancellationToken);

    private async Task<IReadOnlyList<BackupDto>> ListInternalAsync(Guid? installationIdFilter, BackupPayloadKind? kind, CancellationToken cancellationToken)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null)
        {
            return [];
        }

        try
        {
            string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is null)
            {
                return [];
            }

            var all = new List<BackupDto>();
            long total = 0;
            int page = 1;
            do
            {
                PlatformBackupListEnvelope? envelope =
                    await ListPageAsync(baseUri, token, installationIdFilter, kind, page, cancellationToken).ConfigureAwait(false);
                if (envelope is not { IsSuccess: true, Data: not null })
                {
                    AppLogger.Warn($"获取备份列表失败（page={page}）：{envelope?.Message ?? "服务端返回空结果"}", Source, category: LogCategory.External);
                    return [];
                }

                total = envelope.Data.Total;
                if (envelope.Data.Items.Count == 0)
                {
                    break;
                }

                all.AddRange(PlatformBackupContractAdapter.ToLegacyDtos(envelope.Data.Items));
                page++;
            }
            while (all.Count < total && page <= MaxListPages);

            return all;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"获取备份列表失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return [];
        }
    }

    private async Task<PlatformBackupListEnvelope?> ListPageAsync(
        Uri baseUri,
        string token,
        Guid? installationIdFilter,
        BackupPayloadKind? kind,
        int page,
        CancellationToken cancellationToken)
    {
        string namespaceKey = PlatformBackupContractAdapter.DeviceNamespaceKey(CurrentBranch);
        string query = $"page={page}&pageSize={PlatformBackupContractAdapter.ListPageSize}"
                       + $"&namespaceKey={Uri.EscapeDataString(namespaceKey)}";
        if (installationIdFilter is Guid id)
        {
            query += $"&installationId={id:D}";
        }

        if (kind is { } knownKind)
        {
            query += $"&kind={PlatformBackupContractAdapter.ToPlatformKind(knownKind)}";
        }

        using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, $"{BasePath}?{query}"));
        ApplyAuth(message, token);

        using HttpResponseMessage resp = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException(await DescribeFailureAsync(resp, cancellationToken).ConfigureAwait(false));
        }

        return await resp.Content.ReadFromJsonAsync<PlatformBackupListEnvelope>(Json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 下载备份载荷到临时目录（恢复/大载荷下发拉取用）：流式写文件 + 进度 + 按 <c>X-Content-Sha256</c>
    /// （为空时退化用 <c>ETag</c>；或传入的 <paramref name="expectedSha256"/>，下发指令带的服务端哈希优先）校验。
    /// 校验失败删残留并回报未通过。
    /// </summary>
    /// <param name="relativeDownloadUrl">形如 <c>/api/v1/client/backups/{id}/download</c> 的相对地址。</param>
    /// <param name="tempDirectory">落地目录。</param>
    /// <param name="expectedSha256">期望哈希（下发指令携带时优先于响应头）；为空则仅以响应头校验。</param>
    public async Task<BackupDownloadResult> DownloadAsync(
        string relativeDownloadUrl,
        string tempDirectory,
        string? expectedSha256 = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null || string.IsNullOrWhiteSpace(relativeDownloadUrl))
        {
            return BackupDownloadResult.Fail("服务端地址或下载地址无效。");
        }

        string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return BackupDownloadResult.Fail("未获取到服务端访问令牌（请检查服务器连接）。");
        }

        Uri url = new(baseUri, relativeDownloadUrl);
        Directory.CreateDirectory(tempDirectory);
        string destPath = Path.Combine(tempDirectory, ResolveFileName(url));

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyAuth(message, token);

            using HttpResponseMessage resp = await _http
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                throw new HttpRequestException(await DescribeFailureAsync(resp, cancellationToken).ConfigureAwait(false));
            }

            // 平台内联载荷回 X-Content-Sha256；文件载荷还带 ETag="sha256"，响应头缺失时用它兜底
            string? headerSha = GetHeader(resp, "X-Content-Sha256");
            if (string.IsNullOrWhiteSpace(headerSha))
            {
                headerSha = resp.Headers.ETag?.Tag?.Trim('"');
            }

            string? expect = expectedSha256 ?? headerSha;
            long total = resp.Content.Headers.ContentLength ?? -1;

            await using Stream content = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var file = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    downloaded += read;
                    progress?.Report(new DownloadProgress(downloaded, total));
                }

                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            string actualSha = await ComputeFileSha256Async(destPath, cancellationToken).ConfigureAwait(false);
            // 期望哈希缺省时不做完整性判定（下载成功即可）；有期望则必须一致
            bool verified = expect is null || string.Equals(expect, actualSha, StringComparison.OrdinalIgnoreCase);
            if (!verified)
            {
                TryDelete(destPath);
                AppLogger.Warn($"备份下载 sha256 校验失败：期望 {expect}，实际 {actualSha}", Source, category: LogCategory.External);
                return new BackupDownloadResult(false, null, actualSha, "备份完整性校验失败（sha256 不匹配），已删除下载文件。");
            }

            long size = total > 0 ? total : new FileInfo(destPath).Length;
            return new BackupDownloadResult(true, destPath, actualSha, null) { SizeBytes = size };
        }
        catch (OperationCanceledException)
        {
            TryDelete(destPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(destPath);
            AppLogger.Error($"备份下载失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return BackupDownloadResult.Fail(ex.Message);
        }
    }

    private static string CurrentBranch
    {
        get
        {
            try
            {
                return ConfigManager.Instance.Get<VersionBranchSettings>().CurrentBranch;
            }
            catch
            {
                return VersionBranchSettings.DefaultBranchName;
            }
        }
    }

    private static void ApplyAuth(HttpRequestMessage message, string token) =>
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    /// <summary>非 2xx：读取平台错误信封（isSuccess/code/message/traceId）并转成可展示的失败原因。</summary>
    private static async Task<string> DescribeFailureAsync(HttpResponseMessage resp, CancellationToken cancellationToken)
    {
        try
        {
            PlatformErrorEnvelope? envelope =
                await resp.Content.ReadFromJsonAsync<PlatformErrorEnvelope>(Json, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(envelope?.Message))
            {
                return $"服务端返回 {(int)resp.StatusCode} {resp.ReasonPhrase}（code={envelope.Code}）：{envelope.Message}";
            }
        }
        catch
        {
            // 非平台错误信封：退回 HTTP 状态
        }

        return $"服务端返回 {(int)resp.StatusCode} {resp.ReasonPhrase}。";
    }

    private sealed record PlatformErrorEnvelope(bool IsSuccess, int Code, string? Message, string? TraceId);

    private static string ComputeSha256(string payloadJson)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string? GetHeader(HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            return values.FirstOrDefault();
        }
        return resp.Content.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() : null;
    }

    private static string ResolveFileName(Uri url)
    {
        string? name = Path.GetFileName(url.LocalPath);
        // /api/v1/client/backups/{id}/download 末段是 "download"，落到可辨识名以免多备份互相覆盖
        return string.IsNullOrWhiteSpace(name) || name.Equals("download", StringComparison.OrdinalIgnoreCase)
            ? $"backup_{Guid.NewGuid():N}.payload"
            : name;
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct)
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
            // 删除失败不影响结果，交临时目录统一清理
        }
    }
}

/// <summary>上传结果。</summary>
public sealed record BackupUploadResult(bool Success, BackupDto? Backup, string? ErrorMessage)
{
    public static BackupUploadResult Fail(string message) => new(false, null, message);
}

/// <summary>备份下载结果。</summary>
public sealed record BackupDownloadResult(bool Verified, string? FilePath, string? ActualSha256, string? ErrorMessage)
{
    public long SizeBytes { get; init; }

    public static BackupDownloadResult Fail(string message) => new(false, null, null, message);
}
