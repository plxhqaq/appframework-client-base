using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Server.Shared.Contracts;
using Platform.Contracts;
using PlatformCheckUpdateEnvelope = Platform.Contracts.ApiResult<Platform.Contracts.Versions.CheckUpdateResponse>;
using PlatformManifestEnvelope = Platform.Contracts.ApiResult<Platform.Contracts.Versions.ReleaseManifestDto>;
using PlatformVersionCheckRequest = Platform.Contracts.Versions.CheckUpdateRequest;

namespace AppFramework.Communication.Server;

/// <summary>
/// 检查更新 / 安装包下载客户端（ST-12；迁移 M5 改接平台版本模块）。
/// <para>
/// 鉴权复用 <see cref="IServerGateway.GetAccessTokenAsync"/> 的 M2M 服务令牌；端点基于
/// <see cref="IServerGateway.RestBaseUri"/>。所有方法离线/失败均返回可判定的结果（不抛给 UI 线程），
/// 由调用方（ViewModel）翻译成状态与提示。下载走后台流式 + 进度，绝不在 UI 线程读大文件。
/// 平台的检查响应直接带本体运行时清单与全量/增量包，映射见 <see cref="PlatformVersionContractAdapter"/>；
/// 更新器与增量文件仍按旧契约（zip + 按 sha256 下载）交给 AppFramework.Updater。
/// </para>
/// </summary>
public sealed class UpdateClient
{
    private const string Source = "UpdateClient";
    private const string CheckPath = "/api/v1/client/versions/check";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    /// <summary>下载用长超时客户端（大文件；检查/清单查询靠 CancellationToken 收紧）。ResponseHeadersRead 让大文件不进内存。</summary>
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly IServerGateway _gateway;
    private readonly HttpClient _http;

    /// <summary>断点续传下载器（供更新器 zip 与增量差异文件共用；需求 2/5）。</summary>
    private readonly ResumableDownloader _downloader;

    public UpdateClient(IServerGateway gateway)
        : this(gateway, null)
    {
    }

    /// <summary>测试接缝：注入桩 HttpClient，检查/清单/下载可指向桩响应而不发真实请求。</summary>
    internal UpdateClient(IServerGateway gateway, HttpClient? http)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _http = http ?? Http;
        _downloader = new ResumableDownloader(_http);
    }

    /// <summary>
    /// 读取本机更新渠道键：优先用安装器写入的分支配置（<c>currentBranch = productKey</c>），
    /// 空白或仍是旧默认 <c>default</c> 时回退编译期产品身份——平台只按 productKey 建渠道，
    /// 用 <c>default</c> 去查必然 404（渠道不存在）。
    /// </summary>
    private static string ReadChannelKey()
    {
        try
        {
            VersionBranchSettings settings = ConfigManager.Instance.Get<VersionBranchSettings>();
            string configured = (settings.CurrentBranch ?? string.Empty).Trim();
            if (configured.Length > 0
                && !string.Equals(configured, VersionBranchSettings.DefaultBranchName, StringComparison.OrdinalIgnoreCase))
            {
                return configured;
            }
        }
        catch
        {
            // 配置读取失败：按二进制身份兜底，绝不把配置异常抛给更新检查
        }

        return AppBranchIdentity.Current;
    }

    /// <summary>读取本机运行时标识：取当前进程实际 RID，与设备注册、版本清单同一来源。</summary>
    private static string ReadRuntimeIdentifier()
    {
        return ServerClientOptions.CurrentRuntimeIdentifier;
    }

    /// <summary>
    /// 读取平台检查结果：非 2xx 也先解析 <see cref="ApiResult{T}"/> 信封，把业务码与提示带回调用方。
    /// 直接用 <c>EnsureSuccessStatusCode</c> 只会得到「404 (Not Found)」，丢掉「渠道不存在 / 无已发布版本」等关键原因。
    /// </summary>
    private static async Task<(PlatformCheckUpdateEnvelope? Envelope, string? Error)> ReadCheckEnvelopeAsync(
        HttpResponseMessage resp,
        CancellationToken cancellationToken)
    {
        PlatformCheckUpdateEnvelope? envelope = null;
        try
        {
            envelope = await resp.Content.ReadFromJsonAsync<PlatformCheckUpdateEnvelope>(Json, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // 反代/网关错误页不是平台信封：退回按 HTTP 状态码描述
        }
        catch (NotSupportedException)
        {
            // 非 JSON 内容类型（如 nginx 的 text/html 404）同上
        }

        if (resp.IsSuccessStatusCode && envelope is { IsSuccess: true, Data: not null })
        {
            return (envelope, null);
        }

        string? message = envelope?.Message;
        if (resp.IsSuccessStatusCode)
        {
            return (envelope, string.IsNullOrWhiteSpace(message) ? "服务端返回空结果。" : message);
        }

        string error = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}".TrimEnd();
        if (envelope is not null)
        {
            error += string.IsNullOrWhiteSpace(message)
                ? $"（业务码 {envelope.Code}）"
                : $"（业务码 {envelope.Code}：{message}）";
        }

        return (envelope, error);
    }

    /// <summary>渠道不存在时给出可操作的提示（配置/安装包与平台发布线不匹配），其余原样返回服务端原因。</summary>
    private static string BuildCheckError(string channelKey, PlatformCheckUpdateEnvelope? result, string error) =>
        result?.Code == (int)ApiErrorCode.VersionsChannelNotFound
            ? $"更新渠道「{channelKey}」在服务端不存在（渠道未创建或产品身份不匹配）。"
            : error;

    /// <summary>
    /// 检查更新（S4）：上报本地版本 + 当前分支（平台渠道键），返回是否有更新与说明/下载地址。
    /// 离线或失败返回可判定结果（由调用方区分“无更新”与“检查失败”）。
    /// </summary>
    public async Task<UpdateCheckOutcome> CheckUpdateAsync(CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null)
        {
            return UpdateCheckOutcome.Offline();
        }

        try
        {
            string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is null)
            {
                return UpdateCheckOutcome.Failed("未获取到服务端访问令牌（请检查服务器连接与设备账号）。");
            }

            string currentVersion = AppInfoStore.Current.Version;
            string channelKey = ReadChannelKey();
            PlatformVersionCheckRequest request = PlatformVersionContractAdapter.ToCheckRequest(
                channelKey, currentVersion, updaterVersion: null, ReadRuntimeIdentifier());
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, CheckPath))
            {
                Content = JsonContent.Create(request, options: Json)
            };
            ApplyAuth(message, token);

            using HttpResponseMessage resp = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            (PlatformCheckUpdateEnvelope? result, string? error) =
                await ReadCheckEnvelopeAsync(resp, cancellationToken).ConfigureAwait(false);

            if (result?.Code == (int)ApiErrorCode.VersionsNoPublishedRelease)
            {
                // 渠道已建但还没发布版本：不是故障，按“已是最新”处理，避免现场被错误日志误导
                AppLogger.Info($"渠道「{channelKey}」暂无已发布版本，按已是最新处理。", Source, category: LogCategory.External);
                return UpdateCheckOutcome.From(new CheckUpdateResponse(false, currentVersion, channelKey, null, null, null));
            }

            if (error is not null)
            {
                AppLogger.Warn($"检查更新被服务端拒绝（渠道 {channelKey}）：{error}", Source, category: LogCategory.External);
                return UpdateCheckOutcome.Failed(BuildCheckError(channelKey, result, error));
            }

            return UpdateCheckOutcome.From(PlatformVersionContractAdapter.ToLegacyCheck(result!.Data!, currentVersion));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"检查更新失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return UpdateCheckOutcome.Failed(ex.Message);
        }
    }

    /// <summary>
    /// 下载安装包（S2/S12）：流式写临时目录 + 进度回调 + 下载后按响应头 <c>X-Content-Sha256</c> 校验完整性。
    /// 校验失败会删除残留文件并回报 <see cref="InstallerDownloadResult.Verified"/>=false。
    /// </summary>
    /// <param name="installerRelativeUrl">检查更新返回的相对下载地址（平台包端点 <c>/api/v1/client/versions/packages/{id}/download</c>）。</param>
    /// <param name="tempDirectory">下载落地目录（明确临时目录，安装后由调用方清理）。</param>
    /// <param name="progress">下载进度（已下载字节 / 总字节，总未知时为 -1）。</param>
    /// <param name="cancellationToken">取消令牌（取消时残流的临时文件会被删除）。</param>
    public async Task<InstallerDownloadResult> DownloadInstallerAsync(
        string installerRelativeUrl,
        string tempDirectory,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null || string.IsNullOrWhiteSpace(installerRelativeUrl))
        {
            return InstallerDownloadResult.Fail("服务端地址或下载地址无效。");
        }

        string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return InstallerDownloadResult.Fail("未获取到服务端访问令牌（请检查服务器连接）。");
        }

        Uri url = new(baseUri, installerRelativeUrl);
        // 落盘名要等响应头到手才能定（服务端 Content-Disposition 里才是上传原文件名，含 .exe），
        // 故先置 null：头之前的任何异常都不能误删一个“猜出来的”文件。
        string? destPath = null;
        Directory.CreateDirectory(tempDirectory);

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyAuth(message, token);

            // ResponseHeadersRead：先拿头（含 sha256/长度）再流式体，大文件不进内存
            using HttpResponseMessage resp = await _http
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            destPath = Path.Combine(tempDirectory, ResolveDownloadedName(resp, url));
            string? expectedSha = GetHeader(resp, "X-Content-Sha256");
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

            string actualSha = await ComputeSha256Async(destPath, cancellationToken).ConfigureAwait(false);
            bool verified = string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase);
            if (!verified)
            {
                // 校验不过：包不可信，删掉残留，交调用方提示重下
                TryDelete(destPath);
                AppLogger.Warn($"安装包 sha256 校验失败：期望 {expectedSha}，实际 {actualSha}", Source, category: LogCategory.External);
                return new InstallerDownloadResult(false, null, expectedSha, actualSha, 0, "安装包完整性校验失败（sha256 不匹配），已删除下载文件。");
            }

            return new InstallerDownloadResult(true, destPath, expectedSha, actualSha, total > 0 ? total : new FileInfo(destPath).Length, null);
        }
        catch (OperationCanceledException)
        {
            // 取消：半截包不可用，直接删掉（调用方只需提示“已取消”，重试会重新下一个完整包）
            TryDelete(destPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(destPath);
            AppLogger.Error($"安装包下载失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return InstallerDownloadResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 增量更新检查（需求 1/7；平台 <c>POST /api/v1/client/versions/check</c>）：上报本体版本/渠道 + 本地更新器版本，
    /// 服务端一次返回更新器/本体清单/按 sha256 文件下载模板/全量回退地址。离线/失败返回可判定结果。
    /// </summary>
    /// <param name="updaterVersion">本机更新器版本（<c>FileVersionInfo</c> 读取）；null/空 = 未装更新器（服务端应引导回退全量）。</param>
    public async Task<IncrementalCheckOutcome> CheckUpdateIncrementalAsync(string? updaterVersion, CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null)
        {
            return IncrementalCheckOutcome.Offline();
        }

        try
        {
            string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is null)
            {
                return IncrementalCheckOutcome.Failed("未获取到服务端访问令牌（请检查服务器连接与设备账号）。");
            }

            string currentVersion = AppInfoStore.Current.Version;
            string channelKey = ReadChannelKey();
            PlatformVersionCheckRequest request = PlatformVersionContractAdapter.ToCheckRequest(
                channelKey, currentVersion, updaterVersion, ReadRuntimeIdentifier());

            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, CheckPath))
            {
                Content = JsonContent.Create(request, options: Json)
            };
            ApplyAuth(message, token);

            using HttpResponseMessage resp = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            (PlatformCheckUpdateEnvelope? result, string? error) =
                await ReadCheckEnvelopeAsync(resp, cancellationToken).ConfigureAwait(false);

            if (result?.Code == (int)ApiErrorCode.VersionsNoPublishedRelease)
            {
                // 渠道已建但还没发布版本：不是故障，按“已是最新”处理，避免现场被错误日志误导
                AppLogger.Info($"渠道「{channelKey}」暂无已发布版本，按已是最新处理。", Source, category: LogCategory.External);
                return IncrementalCheckOutcome.UpToDate(currentVersion, channelKey);
            }

            if (error is not null)
            {
                AppLogger.Warn($"增量检查更新被服务端拒绝（渠道 {channelKey}）：{error}", Source, category: LogCategory.External);
                return IncrementalCheckOutcome.Failed(BuildCheckError(channelKey, result, error));
            }

            return IncrementalCheckOutcome.From(PlatformVersionContractAdapter.ToLegacyIncremental(
                result!.Data!, currentVersion, ReadRuntimeIdentifier()));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"增量检查更新失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return IncrementalCheckOutcome.Failed(ex.Message);
        }
    }

    /// <summary>
    /// 下载本体运行时清单（需求 2）：GET 平台 <c>/{channel}/{version}/manifest</c>，平台信封内的
    /// <c>ReleaseManifestDto</c> 映射为旧 <see cref="UpdateManifestDto"/>。失败/离线返回 null（调用方据此回退全量）。
    /// </summary>
    public async Task<UpdateManifestDto?> DownloadManifestAsync(string manifestRelativeUrl, CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null || string.IsNullOrWhiteSpace(manifestRelativeUrl))
        {
            return null;
        }

        try
        {
            string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is null)
            {
                return null;
            }

            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, manifestRelativeUrl));
            ApplyAuth(message, token);

            using HttpResponseMessage resp = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            PlatformManifestEnvelope? result =
                await resp.Content.ReadFromJsonAsync<PlatformManifestEnvelope>(Json, cancellationToken).ConfigureAwait(false);
            return result is { IsSuccess: true, Data: not null }
                ? PlatformVersionContractAdapter.ToLegacyManifest(result.Data)
                : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"下载更新清单失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return null;
        }
    }

    /// <summary>
    /// 下载并替换更新器分发包（需求 9：先更新更新器）。改 zip 分发：断点续传下载 zip → 按 <paramref name="expectedSha256"/>
    /// 校验整包 → 解压包内全部文件到 <paramref name="updaterDir"/>（覆盖同名，仅取条目的基本文件名以防目录穿越）。
    /// 任一步失败均保留旧更新器（<see cref="ResumableDownloader"/> 只在校验通过后落地 zip；解压在其后进行）。
    /// </summary>
    /// <param name="updaterRelativeUrl">更新器 zip 下载地址（相对服务端基址）。</param>
    /// <param name="updaterDir">更新器目录 <c>{app}\Updater</c>：zip 落地与解压目标。</param>
    public async Task<ResumeDownloadResult> DownloadUpdaterAsync(
        string updaterRelativeUrl,
        string updaterDir,
        string? expectedSha256,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null || string.IsNullOrWhiteSpace(updaterRelativeUrl) || string.IsNullOrWhiteSpace(updaterDir))
        {
            return ResumeDownloadResult.Fail("服务端地址或更新器下载地址无效。", null);
        }

        string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return ResumeDownloadResult.Fail("未获取到服务端访问令牌（请检查服务器连接）。", null);
        }

        // 瞬态 zip 落在更新器目录内（与本体/更新器同卷，解压与替换不跨盘）；用固定名以支持断点续传。
        string zipPath = Path.Combine(updaterDir, "AppFramework.Updater.zip");
        try
        {
            Directory.CreateDirectory(updaterDir);

            // 1) 下载并校验整包（校验失败则不落地，旧更新器原样保留）。
            ResumeDownloadResult dl = await _downloader.DownloadAsync(
                new Uri(baseUri, updaterRelativeUrl), zipPath, expectedSha256,
                msg => ApplyAuth(msg, token), progress, cancellationToken).ConfigureAwait(false);
            if (!dl.Success)
            {
                return dl;
            }

            // 2) 解压到更新器目录（覆盖同名）。此处更新器未运行，exe 未被占用，可安全替换。
            ExtractUpdaterZip(zipPath, updaterDir);
            return dl;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"更新器下载/解压失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return ResumeDownloadResult.Fail(ex.Message, null);
        }
        finally
        {
            TryDelete(zipPath);
        }
    }

    /// <summary>把更新器 zip 内全部文件条目解压到 <paramref name="updaterDir"/>；仅取条目基本文件名（防 <c>../</c> 穿越），覆盖同名。</summary>
    private static void ExtractUpdaterZip(string zipPath, string updaterDir)
    {
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            // 基本文件名：剥掉包内可能存在的目录前缀（如 app/），杜绝写往目录外。
            string name = Path.GetFileName(entry.FullName.Replace('\\', '/'));
            if (string.IsNullOrEmpty(name))
            {
                continue; // 目录条目或空名
            }

            entry.ExtractToFile(Path.Combine(updaterDir, name), overwrite: true);
        }
    }

    /// <summary>
    /// 按文件增量下载差异集合（需求 2/5）：逐个用 <see cref="ResumableDownloader"/> 续传下载到 <paramref name="stagedDir"/>\{relpath}，
    /// 每个完成即校验 sha256；已完成项记入 <c>resume-state.json</c>（重进跳过），取消保留断点。
    /// </summary>
    /// <param name="entries">需下载的目标条目（本地缺失/变更）。</param>
    /// <param name="fileUrlTemplate">按文件下载模板：平台给 <c>{sha256}</c>（内容寻址），旧服务端给 <c>{path}</c>；两者都支持。</param>
    /// <param name="stagedDir">暂存目录 <c>{app}\Temp\UpdateStage\{version}</c>。</param>
    public async Task<UpdateFilesDownloadResult> DownloadUpdateFilesAsync(
        IReadOnlyList<UpdateManifestEntry> entries,
        string fileUrlTemplate,
        string stagedDir,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null || string.IsNullOrWhiteSpace(fileUrlTemplate))
        {
            return UpdateFilesDownloadResult.Fail("服务端地址或文件下载模板无效。");
        }
        if (entries is null || entries.Count == 0)
        {
            return UpdateFilesDownloadResult.Ok(0, 0);
        }

        string? token = await _gateway.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return UpdateFilesDownloadResult.Fail("未获取到服务端访问令牌（请检查服务器连接）。");
        }

        Directory.CreateDirectory(stagedDir);
        string resumeStatePath = Path.Combine(stagedDir, "resume-state.json");
        HashSet<string> completed = LoadResumeState(resumeStatePath);

        // 进度按整批聚合（需求：百分比 = 已下字节 / 全部待下字节）：下载器报的是“单文件已下/单文件总”，
        // 直接透传会让每个小文件都从 0% 跑到 100%，进度条来回跳动。总字节未知（清单全为 0）时逐文件原样上报。
        long totalBytes = 0;
        foreach (UpdateManifestEntry e in entries)
        {
            totalBytes += Math.Max(0, e.Size);
        }
        CumulativeDownloadProgress? cumulative = progress is not null && totalBytes > 0
            ? new CumulativeDownloadProgress(progress, totalBytes)
            : null;

        int done = 0;
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                UpdateManifestEntry entry = entries[i];
                string dest = Path.Combine(stagedDir, entry.Path.Replace('/', Path.DirectorySeparatorChar));

                if (completed.Contains(entry.Path))
                {
                    done++;
                    cumulative?.AddCompleted(entry.Size); // 续传跳过：字节直接计入基线，整体进度不从 0 重来
                    continue; // 上次已下并校验通过，续传跳过
                }

                // 平台按内容寻址（download/{sha256}）；保留 {path} 分支以兼容旧模板
                string url = fileUrlTemplate.Contains("{sha256}", StringComparison.Ordinal)
                    ? fileUrlTemplate.Replace("{sha256}", entry.Sha256, StringComparison.Ordinal)
                    : fileUrlTemplate.Replace("{path}", Uri.EscapeDataString(entry.Path), StringComparison.Ordinal);
                ResumeDownloadResult r = await _downloader.DownloadAsync(
                    new Uri(baseUri, url), dest, entry.Sha256,
                    msg => ApplyAuth(msg, token), cumulative, cancellationToken).ConfigureAwait(false);

                if (!r.Success)
                {
                    return UpdateFilesDownloadResult.Fail($"文件 {entry.Path} 下载/校验失败：{r.ErrorMessage}");
                }

                completed.Add(entry.Path);
                SaveResumeState(resumeStatePath, completed);
                done++;
                cumulative?.AddCompleted(entry.Size);
            }

            return UpdateFilesDownloadResult.Ok(done, entries.Count);
        }
        catch (OperationCanceledException)
        {
            // 取消：已完成项已记入 resume-state，partial 由下载器保留；上层据 resume-state 重进续传
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"增量文件下载失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return UpdateFilesDownloadResult.Fail(ex.Message);
        }
    }

    private static HashSet<string> LoadResumeState(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string[]? arr = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path), Json);
                return arr is null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(arr, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"读取续传状态失败（忽略，重头下载）：{ex.Message}", Source, category: LogCategory.External);
        }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private static void SaveResumeState(string path, HashSet<string> completed)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(completed, Json));
        }
        catch
        {
            // 续传状态写失败不影响本次下载正确性
        }
    }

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

    private static string ResolveFileName(Uri url)
    {
        string? name = Path.GetFileName(url.LocalPath);
        return string.IsNullOrWhiteSpace(name) ? $"installer_{DateTime.Now:yyyyMMddHHmmss}.exe" : name;
    }

    /// <summary>
    /// 下载落盘名：优先用服务端 <c>Content-Disposition</c> 里的原名（下载端点用上传原文件名作下载名），
    /// 取不到则回退 URL 末段（旧服务端只会给版本号）。两条路径都保证有扩展名：
    /// 安装包最终靠 <c>Process.Start(UseShellExecute=true)</c> 拉起，无扩展名会被 Shell 判为未知类型而启动失败。
    /// 名称最后统一过一遍 <see cref="Path.GetFileName"/>：服务端只给文件名，但响应头可被中间环节改写成带路径的分量，
    /// 而 <c>Path.Combine(tempDirectory, 含根路径的名字)</c> 会直接丢弃临时目录，不能只信远端。
    /// </summary>
    private static string ResolveDownloadedName(HttpResponseMessage resp, Uri url)
    {
        ContentDispositionHeaderValue? cd = resp.Content.Headers.ContentDisposition;
        // 非 ASCII 名走 filename*（UTF-8 解码后的 FileNameStar），ASCII 名走 filename（可能带引号）
        string? name = CleanName(cd?.FileNameStar) ?? CleanName(cd?.FileName);
        name ??= ResolveFileName(url);
        name = Path.GetFileName(name);
        return Path.HasExtension(name) ? name : name + ".exe";

        static string? CleanName(string? raw)
        {
            string? trimmed = raw?.Trim('"', ' ');
            return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDelete(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 删除失败不影响结果，交临时目录后续统一清理
        }
    }
}

/// <summary>
/// 批量差异下载的聚合进度适配器：把 <see cref="ResumableDownloader"/> 上报的“单文件已下/单文件总”
/// 换算成“整批已下/整批总”后转发，使进度条百分比与“正在下载 X / Y”文案在整个差异集合上单向推平。
/// 逐文件 await、基线只在整文件到手时前移，无并发写，故不加锁。
/// </summary>
public sealed class CumulativeDownloadProgress : IProgress<DownloadProgress>
{
    private readonly IProgress<DownloadProgress> _inner;
    private readonly long _totalBytes;
    private long _completedBytes;

    public CumulativeDownloadProgress(IProgress<DownloadProgress> inner, long totalBytes)
    {
        _inner = inner;
        _totalBytes = totalBytes;
    }

    /// <summary>单文件的一轮进度（<see cref="IProgress{T}"/> 回调）：叠加已完成基线后转发，并夹到总长（避免续传留下的 partial 字节与基线重叠致超 100%）。</summary>
    public void Report(DownloadProgress value)
    {
        long downloaded = Math.Min(_totalBytes, _completedBytes + Math.Max(0, value.DownloadedBytes));
        _inner.Report(new DownloadProgress(downloaded, _totalBytes));
    }

    /// <summary>一个文件整体到手（下完或续传跳过）：其字节数并入基线。</summary>
    public void AddCompleted(long bytes) => _completedBytes = Math.Min(_totalBytes, _completedBytes + Math.Max(0, bytes));
}

/// <summary>下载进度：已下载字节与总字节（总未知时 <see cref="TotalBytes"/> 为 -1）。</summary>
public readonly record struct DownloadProgress(long DownloadedBytes, long TotalBytes)
{
    /// <summary>完成百分比（0-100）；总长未知时返回 -1（调用方显示已下载字节数）。</summary>
    public double Percent => TotalBytes > 0 ? (double)DownloadedBytes / TotalBytes * 100d : -1d;
}

/// <summary>安装包下载结果。</summary>
public sealed record InstallerDownloadResult(bool Verified, string? FilePath, string? ExpectedSha256, string? ActualSha256, long SizeBytes, string? ErrorMessage)
{
    public static InstallerDownloadResult Fail(string message) => new(false, null, null, null, 0, message);
}

/// <summary>
/// 检查更新结果封装：区分“有更新 / 已最新 / 离线 / 失败”，避免调用方再判空壳。
/// </summary>
public sealed record UpdateCheckOutcome
{
    public UpdateCheckState State { get; init; }
    public bool HasUpdate => State == UpdateCheckState.UpdateAvailable;
    public CheckUpdateResponse? Response { get; init; }
    public string? ErrorMessage { get; init; }

    public static UpdateCheckOutcome From(CheckUpdateResponse response) =>
        new() { State = response.HasUpdate ? UpdateCheckState.UpdateAvailable : UpdateCheckState.UpToDate, Response = response };

    public static UpdateCheckOutcome Offline() => new() { State = UpdateCheckState.Offline, ErrorMessage = "服务器未连接。" };

    public static UpdateCheckOutcome Failed(string message) => new() { State = UpdateCheckState.Failed, ErrorMessage = message };
}

/// <summary>检查更新状态机取值。</summary>
public enum UpdateCheckState
{
    /// <summary>尚未检查。</summary>
    Idle,
    /// <summary>检查中。</summary>
    Checking,
    /// <summary>有可用更新。</summary>
    UpdateAvailable,
    /// <summary>已是最新。</summary>
    UpToDate,
    /// <summary>离线（网关未在线）。</summary>
    Offline,
    /// <summary>检查失败。</summary>
    Failed,
}

/// <summary>
/// 增量检查更新结果封装：区分“需更新 / 已最新 / 离线 / 失败”，携 <see cref="Response"/> 供 ViewModel 编排增量优先+回退。
/// </summary>
public sealed record IncrementalCheckOutcome
{
    public UpdateCheckState State { get; init; }
    public CheckUpdateIncrementalResponse? Response { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>是否有本次更新的任一目标（更新器或本体）。</summary>
    public bool HasAnything => Response is not null && (Response.HasUpdaterUpdate || Response.HasUpdate);

    public static IncrementalCheckOutcome From(CheckUpdateIncrementalResponse response) =>
        new() { State = UpdateCheckState.UpdateAvailable, Response = response };

    /// <summary>渠道暂无已发布版本：明确按“已是最新”返回，而不是抛失败（现场首次部署时属正常状态）。</summary>
    public static IncrementalCheckOutcome UpToDate(string currentVersion, string channelKey) =>
        new()
        {
            State = UpdateCheckState.UpToDate,
            Response = new CheckUpdateIncrementalResponse(
                HasUpdaterUpdate: false,
                Updater: null,
                HasUpdate: false,
                LatestVersion: currentVersion,
                LatestBranch: channelKey,
                ManifestUrl: null,
                FileUrlTemplate: null,
                ReleaseNotes: null,
                ReleaseTime: null,
                FallbackInstallerUrl: null),
        };

    public static IncrementalCheckOutcome Offline() => new() { State = UpdateCheckState.Offline, ErrorMessage = "服务器未连接。" };

    public static IncrementalCheckOutcome Failed(string message) => new() { State = UpdateCheckState.Failed, ErrorMessage = message };
}

/// <summary>增量文件批量下载结果。</summary>
public sealed record UpdateFilesDownloadResult(bool Success, int DownloadedCount, int TotalCount, string? ErrorMessage)
{
    public static UpdateFilesDownloadResult Ok(int downloaded, int total) => new(true, downloaded, total, null);
    public static UpdateFilesDownloadResult Fail(string message) => new(false, 0, 0, message);
}
