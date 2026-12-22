using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Rendering;
using AppFramework.Server.Shared.Contracts;

namespace AppFramework.Service.Documents;

/// <summary>
/// 客户端文档本地副本与增量同步（ST-14 §2/§4-3）。
/// <para>
/// 本地副本目录：配置目录 <c>ClientDocs/</c>（<see cref="IConfigManager.BaseDirectory"/> 下），
/// 索引 <c>manifest.cache.json</c> 记录每文档的 <c>content_hash</c> 与落盘文件名；
/// 同步时与服务端清单逐 hash 比对，仅下载变化项（新文档/内容替换），未变化项跳过。
/// </para>
/// 写入纪律（§7 风险项）：下载先落 <c>staging/</c> 暂存并经 sha256 校验，正式文件用
/// “旧件挪备份 → 新件改名顶上 → 删备份”的原子替换序；任一步失败旧副本原样可回滚，
/// 绝不存在半写文件。清单获取失败（区别于空清单）时不做任何陈旧清理，防误删本地副本。
/// 内置种子：若 <c>AppFramework.Resources</c> 仍嵌入文档资源，首启释放到本地（离线可读的底）；
/// 服务端出现同内容文档后种子条目并入正式条目，之后按服务端清单管理生命周期。
/// 当前默认不嵌入「客户端快速上手」（文档仍在完善，移出框架源码树放到仓库 docs/），
/// 升级机器上历史遗留下的种子条目与文件会在启动时清掉。
/// 同步/在线浏览都在本层，UI（<c>DocumentsViewModel</c>）只做翻译与刷新；整服务单例。
/// </summary>
public sealed class DocumentSyncService : IDisposable
{
    private const string Source = "DocumentSync";

    /// <summary>
    /// 内置文档资源前缀（若 AppFramework.Resources 嵌入文档资源，首启释放到本地；当前默认不嵌入任何种子）。
    /// csproj 里用 <c>LogicalName</c> 把名字钉成“前缀 + 相对路径”，因此这底下的 Markdown 与图片都能保持目录结构释放。
    /// </summary>
    private const string SeedResourcePrefix = "AppFramework.Resources.Documents/";

    private const string IndexFileName = "manifest.cache.json";

    private readonly DocumentClient _client;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly Lock _indexGate = new();
    private readonly Dictionary<Guid, LocalDocEntry> _index;

    public DocumentSyncService(DocumentClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        LocalDirectory = Path.Combine(ConfigManager.Instance.BaseDirectory, "ClientDocs");
        _index = LoadIndex();
        EnsureDirectory();
        SeedIfMissing();
    }

    /// <summary>本地副本根目录（配置目录 ClientDocs/）。</summary>
    public string LocalDirectory { get; }

    /// <summary>本地副本清单（按更新时间倒序；只回仍在磁盘上的条目——手工清理目录后列表与真相一致）。</summary>
    public IReadOnlyList<LocalDocEntry> GetLocalDocs()
    {
        lock (_indexGate)
        {
            return [.. _index.Values
                .Where(e => File.Exists(Path.Combine(LocalDirectory, e.FileName)))
                .OrderByDescending(e => e.UpdatedAt)];
        }
    }

    /// <summary>取本地副本的绝对路径；文件已不在磁盘时返回 null（调用方把条目视为不可读）。</summary>
    public string? ResolveLocalPath(LocalDocEntry entry)
    {
        string path = Path.Combine(LocalDirectory, entry.FileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// 扩展名是否可内嵌渲染（Markdown 与纯文本族，口径取 <see cref="DocumentFormatPolicy"/>）；
    /// PDF/HTML 等富格式不在客户端内渲染，由调用方交系统默认程序打开。
    /// </summary>
    public static bool IsInlineViewable(string fileName) => DocumentFormatPolicy.CanRender(fileName);

    /// <summary>内嵌渲染时是否按 Markdown 语法解析（否则等宽直出）。</summary>
    public static bool IsMarkdownSource(string fileName) => DocumentFormatPolicy.IsMarkdownSource(fileName);

    /// <summary>
    /// 增量同步（§4-3）：拉清单 → 逐 hash 比对，变化项下载到暂存、校验、原子替换 → 清理服务端已删条目。
    /// 单入口串行（<see cref="_syncGate"/>）：自动更新触发点与手动刷新并发时后到者排队，天然幂等。
    /// 清单获取失败（含离线）直接返回失败且不动本地——失败绝不能被当成空清单，否则误删全部副本。
    /// </summary>
    public async Task<DocSyncOutcome> SyncAsync(CancellationToken cancellationToken = default)
    {
        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocumentManifestResult manifest = await _client.GetManifestAsync(cancellationToken).ConfigureAwait(false);
            if (!manifest.Success)
            {
                return new DocSyncOutcome(false, manifest.ErrorMessage ?? "获取清单失败。", new DocSyncSummary());
            }

            var summary = new DocSyncSummary();
            string stagingDir = Path.Combine(LocalDirectory, "staging");
            Directory.CreateDirectory(stagingDir);

            foreach (DocumentManifestDto dto in manifest.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // 增量判断：hash 相同且文件在 → 跳过（种子行未收编前不参与，收编见 PruneStale）
                bool cached;
                lock (_indexGate)
                {
                    cached = _index.TryGetValue(dto.DocumentId, out LocalDocEntry? existing)
                        && existing.ContentHash == dto.ContentHash
                        && !existing.IsBuiltInSeed
                        && File.Exists(Path.Combine(LocalDirectory, existing.FileName));
                }
                if (cached)
                {
                    summary.Skipped++;
                    continue;
                }

                DocumentFileResult file = await _client
                    .DownloadFileAsync(dto.DocumentId, stagingDir, dto.ContentHash, null, cancellationToken)
                    .ConfigureAwait(false);
                if (!file.Verified || file.TempFilePath is null)
                {
                    summary.Failed++;
                    summary.FirstError ??= $"{dto.Title}：{file.ErrorMessage ?? "下载校验失败"}";
                    continue;
                }

                string finalName = BuildFinalName(dto, file.TempFilePath, file.OriginalFileName);
                if (PromoteStaged(dto, file.TempFilePath, finalName))
                {
                    summary.Downloaded++;
                }
                else
                {
                    summary.Failed++;
                    summary.FirstError ??= $"{dto.Title}：本地副本替换失败（旧副本已保留）";
                }
            }

            // 服务端已消失/种子收编的清理（仅清单成功时才走到这里）
            summary.Removed = PruneStale(manifest.Items);

            // 暂存残件兜底清理（校验失败的残留 Client 层已删，这里扫历史事故遗留）
            TryClearDirectory(stagingDir);

            string? error = summary.Failed > 0 ? summary.FirstError : null;
            return new DocSyncOutcome(summary.Failed == 0, error, summary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"文档同步失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return new DocSyncOutcome(false, ex.Message, new DocSyncSummary());
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>
    /// 在线查看（§3）：流式下载单文档到 <c>OnlineCache/</c>（不进本地副本、不受清单生命周期管理），
    /// 按 <c>{id}-{hash}</c> 命名命中即免重下；返回校验过的本地绝对路径交 UI 渲染/打开。
    /// </summary>
    public async Task<OnlinePreview> ViewOnlineAsync(DocumentManifestDto dto, CancellationToken cancellationToken = default)
    {
        string cacheDir = Path.Combine(LocalDirectory, "OnlineCache");

        try
        {
            string hash = dto.ContentHash;
            string? hit = FindOnlineCacheFile(cacheDir, dto.DocumentId, hash);
            if (hit is not null && string.Equals(
                    await ComputeSha256Async(hit, cancellationToken).ConfigureAwait(false),
                    hash, StringComparison.OrdinalIgnoreCase))
            {
                return new OnlinePreview(true, hit, null);
            }

            Directory.CreateDirectory(cacheDir);
            DocumentFileResult file = await _client
                .DownloadFileAsync(dto.DocumentId, cacheDir, hash, null, cancellationToken)
                .ConfigureAwait(false);
            if (!file.Verified || file.TempFilePath is null)
            {
                return new OnlinePreview(false, null, file.ErrorMessage ?? "下载校验失败。");
            }

            // 平铺命名 {id:N}-{hash}{ext}：hash 段供命中判定，扩展名供渲染器判类型
            string target = Path.Combine(cacheDir, $"{dto.DocumentId:N}-{hash}{Path.GetExtension(file.TempFilePath)}");
            if (File.Exists(target))
            {
                File.Delete(target);
            }
            File.Move(file.TempFilePath, target);

            // 同一文档旧 hash 的缓存只留最新一份，防在线浏览把目录越滚越大
            TryTrimOnlineCache(cacheDir, dto.DocumentId, hash);
            return new OnlinePreview(true, target, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"在线查看文档失败：{ex.Message}", ex, Source, category: LogCategory.External);
            return new OnlinePreview(false, null, ex.Message);
        }
    }

    /// <summary>
    /// 只拉服务端清单用于列表展示（不下载、不动本地副本）。
    /// 失败（含离线）以结果对象表达，调用方不得把失败当成“服务端没有文档”去清理本地。
    /// </summary>
    public Task<DocumentManifestResult> GetManifestAsync(CancellationToken cancellationToken = default) =>
        _client.GetManifestAsync(cancellationToken);

    /// <summary>
    /// 取文档正文里的远程图片（绝对 http/https 地址）：直接做给 <c>MarkdownFlowRenderer</c>
    /// 的 <c>ImageResolver</c>。本地相对路径与 data URI 由渲染器自己处理，不会走到这里。
    /// </summary>
    public Task<byte[]?> FetchImageAsync(string src, CancellationToken cancellationToken) =>
        _client.GetImageAsync(src, cancellationToken);

    // ===== 原子写入 =====

    /// <summary>把校验过的暂存件原子顶上正式名：旧件挪备份 → 新件改名 → 写索引 → 删备份；失败回滚旧件。</summary>
    private bool PromoteStaged(DocumentManifestDto dto, string stagedPath, string finalName)
    {
        string finalPath = Path.Combine(LocalDirectory, finalName);
        string backupPath = finalPath + ".old";

        try
        {
            if (File.Exists(finalPath))
            {
                if (File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }
                File.Move(finalPath, backupPath);
            }

            File.Move(stagedPath, finalPath, overwrite: false);

            lock (_indexGate)
            {
                _index[dto.DocumentId] = new LocalDocEntry(
                    dto.DocumentId, dto.Title, dto.ApplicableVersion, dto.ContentHash, dto.SizeBytes,
                    dto.UpdatedAt, finalName, IsBuiltInSeed: false);
                WriteIndex();
            }

            if (File.Exists(backupPath))
            {
                File.Delete(backupPath);
            }
            return true;
        }
        catch (Exception ex)
        {
            // 顶上失败：备份回滚，旧副本继续可用（§7：防止半写损坏内置文档）
            AppLogger.Error($"文档“{dto.Title}”替换失败：{ex.Message}", ex, Source, category: LogCategory.Data);
            try
            {
                if (!File.Exists(finalPath) && File.Exists(backupPath))
                {
                    File.Move(backupPath, finalPath);
                }
            }
            catch (Exception rollbackEx)
            {
                AppLogger.Error($"旧副本回滚失败：{rollbackEx.Message}", rollbackEx, Source, category: LogCategory.Data);
            }
            return false;
        }
    }

    /// <summary>
    /// 清理服务端清单里已不存在的本地条目（返回清理数），并把与服务端同内容/hash 的种子行收编为正式条目。
    /// 两条规则保副本：种子未被收编前不参与陈旧清理；清单不可信的调用根本到不了这里。
    /// </summary>
    private int PruneStale(IReadOnlyList<DocumentManifestDto> manifestItems)
    {
        List<LocalDocEntry> stale;
        lock (_indexGate)
        {
            bool changed = false;
            stale = [];

            // 种子收编：服务端已有同 hash 文档 → 种子行改写为该正式条目（文件不动，索引归服务端管理）
            LocalDocEntry[] seeds = [.. _index.Values.Where(e => e.IsBuiltInSeed)];
            foreach (LocalDocEntry seed in seeds)
            {
                DocumentManifestDto? twin = manifestItems.FirstOrDefault(m => m.ContentHash == seed.ContentHash);
                if (twin is null)
                {
                    continue;
                }
                _index.Remove(seed.DocumentId);
                if (!_index.ContainsKey(twin.DocumentId))
                {
                    _index[twin.DocumentId] = seed with
                    {
                        DocumentId = twin.DocumentId,
                        Title = twin.Title,
                        ApplicableVersion = twin.ApplicableVersion,
                        UpdatedAt = twin.UpdatedAt,
                        IsBuiltInSeed = false,
                    };
                }
                changed = true;
            }

            foreach (LocalDocEntry entry in _index.Values
                         .Where(e => !e.IsBuiltInSeed && manifestItems.All(m => m.DocumentId != e.DocumentId))
                         .ToArray())
            {
                _index.Remove(entry.DocumentId);
                stale.Add(entry);
                changed = true;
            }

            if (changed)
            {
                WriteIndex();
            }
        }

        int removed = 0;
        foreach (LocalDocEntry entry in stale)
        {
            string path = Path.Combine(LocalDirectory, entry.FileName);
            string backup = path + ".del";
            try
            {
                // 先改名再删：删一半失败时文件仍在（备份名），下次同步清理，不留“索引没了文件还占着”的脏状态
                if (File.Exists(path))
                {
                    if (File.Exists(backup))
                    {
                        File.Delete(backup);
                    }
                    File.Move(path, backup);
                    File.Delete(backup);
                    removed++;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"清理陈旧文档副本失败（保留现状）：{entry.FileName}，{ex.Message}", Source, category: LogCategory.Data);
            }
        }
        return removed;
    }

    // ===== 命名与路径 =====

    /// <summary>正式文件名：id 前缀（防同名覆盖）+ 可读原始名（去非法字符），扩展名随下载回显。</summary>
    private static string BuildFinalName(DocumentManifestDto dto, string stagedPath, string? originalName)
    {
        string ext = Path.GetExtension(stagedPath);
        string display = SanitizeFileName(originalName) ?? SanitizeFileName(dto.Title) ?? "document";
        if (!string.IsNullOrWhiteSpace(ext) && !display.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        {
            display += ext;
        }
        return $"{dto.DocumentId:N}-{display}";
    }

    private static string? SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        name = name.Trim();
        if (name.Length == 0)
        {
            return null;
        }
        return name.Length > 80 ? name[^80..] : name;
    }

    private static string? FindOnlineCacheFile(string cacheDir, Guid id, string hash)
    {
        if (!Directory.Exists(cacheDir))
        {
            return null;
        }
        try
        {
            return Directory.GetFiles(cacheDir, $"{id:N}-{hash}.*").FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static void TryTrimOnlineCache(string cacheDir, Guid id, string keepHash)
    {
        try
        {
            foreach (string old in Directory.GetFiles(cacheDir, $"{id:N}-*"))
            {
                if (old.Contains($"-{keepHash}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                TryDeleteFile(old);
            }
        }
        catch
        {
            // 缓存清理是尽力而为
        }
    }

    // ===== 索引与目录 =====

    private void EnsureDirectory()
    {
        try
        {
            Directory.CreateDirectory(LocalDirectory);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"创建本地文档目录失败：{ex.Message}", ex, Source, category: LogCategory.Data);
        }
    }

    /// <summary>
    /// 释放内置文档：把 <c>AppFramework.Resources/Documents/</c> 下的嵌入资源（Markdown 正文 + 正文引用的图片）
    /// 落到本地副本目录，相对子路径原样保留——文档里的 <c>![说明](images/x.png)</c> 就靠这个目录结构解析。
    /// 只在“缺失或内容变了”时写：装了新版自动刷新，用户手工删了会补回，其余不动磁盘。
    /// Markdown 同时进索引成一行可列表的本地副本；失败不抖响，在线后可由同步补齐。
    /// 当前资源工程未嵌入任何种子文档；本方法同时清掉旧版本释放过、现已不再嵌入的种子条目与文件。
    /// </summary>
    private void SeedIfMissing()
    {
        try
        {
            System.Reflection.Assembly assembly = typeof(AppFramework.Resources.Internationalization.Language.LanguageResource).Assembly;
            HashSet<string> activeSeedPaths = new(StringComparer.OrdinalIgnoreCase);
            foreach (string resourceName in assembly.GetManifestResourceNames())
            {
                if (!resourceName.StartsWith(SeedResourcePrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string relativePath = resourceName[SeedResourcePrefix.Length..].Replace('\\', Path.DirectorySeparatorChar);
                activeSeedPaths.Add(relativePath);

                byte[]? bytes = ReadResourceBytes(assembly, resourceName);
                if (bytes is null || bytes.Length == 0)
                {
                    continue;
                }

                string targetPath = Path.Combine(LocalDirectory, relativePath);
                string sourceHash = HashBytes(bytes);
                if (File.Exists(targetPath) && string.Equals(ComputeSha256(targetPath), sourceHash, StringComparison.OrdinalIgnoreCase))
                {
                    // 磁盘上已是这份内容，只需保证索引里有行（旧版本升级时索引可能还没建）
                    if (DocumentFormatPolicy.IsMarkdownSource(relativePath))
                    {
                        IndexSeed(relativePath, sourceHash);
                    }
                    continue;
                }

                if (!WriteFileAtomically(targetPath, bytes))
                {
                    continue;
                }

                if (DocumentFormatPolicy.IsMarkdownSource(relativePath))
                {
                    IndexSeed(relativePath, sourceHash);
                }
            }

            PruneObsoleteSeeds(activeSeedPaths);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"释放内置种子文档失败：{ex.Message}", ex, Source, category: LogCategory.Data);
        }
    }

    /// <summary>清除旧版本释放过、当前已不再嵌入的内置种子条目与磁盘文件（只动 IsBuiltInSeed 行，不碰服务端副本）。</summary>
    private void PruneObsoleteSeeds(HashSet<string> activeSeedPaths)
    {
        List<LocalDocEntry> obsolete;
        lock (_indexGate)
        {
            obsolete = [.. _index.Values.Where(e => e.IsBuiltInSeed && !activeSeedPaths.Contains(e.FileName))];
            if (obsolete.Count == 0)
            {
                return;
            }

            foreach (LocalDocEntry entry in obsolete)
            {
                _index.Remove(entry.DocumentId);
            }
            WriteIndex();
        }

        foreach (LocalDocEntry entry in obsolete)
        {
            try
            {
                string path = Path.Combine(LocalDirectory, entry.FileName);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"清理已下线内置文档失败（{entry.FileName}）：{ex.Message}", Source, category: LogCategory.Data);
            }
        }
    }

    private static byte[]? ReadResourceBytes(System.Reflection.Assembly assembly, string resourceName)
    {
        try
        {
            using Stream? stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                AppLogger.Warn($"内置文档资源不存在（{resourceName}），跳过释放。", Source, category: LogCategory.Data);
                return null;
            }
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (Exception ex)
        {
            AppLogger.Error($"读取内置文档资源失败（{resourceName}）：{ex.Message}", ex, Source, category: LogCategory.Data);
            return null;
        }
    }

    /// <summary>临时名写入后改名顶上：跟同步一个原子纪律，掉电不会留下半写的文档或图片。</summary>
    private static bool WriteFileAtomically(string targetPath, byte[] bytes)
    {
        try
        {
            string? dir = Path.GetDirectoryName(targetPath);
            if (dir is not null)
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = targetPath + ".new";
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }
            File.Move(tmp, targetPath);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"释放内置文档失败（{Path.GetFileName(targetPath)}）：{ex.Message}", ex, Source, category: LogCategory.Data);
            return false;
        }
    }

    /// <summary>把刚释放的 Markdown 登进索引（hash 未变则不重写）；id 由相对路径推导，跨版本稳定。</summary>
    private void IndexSeed(string relativePath, string hash)
    {
        Guid id = DeriveSeedId(relativePath);
        try
        {
            var info = new FileInfo(Path.Combine(LocalDirectory, relativePath));
            lock (_indexGate)
            {
                if (_index.TryGetValue(id, out LocalDocEntry? existing)
                    && existing.ContentHash == hash
                    && existing.FileName == relativePath)
                {
                    return;
                }

                _index[id] = new LocalDocEntry(
                    id, DeriveTitle(relativePath, Path.Combine(LocalDirectory, relativePath)),
                    null, hash, info.Length,
                    new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                    relativePath, IsBuiltInSeed: true);
                WriteIndex();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"登记内置文档失败（{relativePath}）：{ex.Message}", ex, Source, category: LogCategory.Data);
        }
    }

    /// <summary>种子条目固定标识：由相对路径推导，保证同一个内置文档跨版本、重装后仍是同一行（可被服务端同 hash 条目收编）。</summary>
    private static Guid DeriveSeedId(string relativePath) =>
        new(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("seed:" + relativePath.Replace('\\', '/').ToLowerInvariant()))[..16]);

    /// <summary>标题取正文首个 ATX 一级标题，拿不到就用文件名——内置文档改标题不用改代码。</summary>
    private static string DeriveTitle(string relativePath, string fullPath)
    {
        string fallback = Path.GetFileNameWithoutExtension(relativePath);
        try
        {
            foreach (string line in File.ReadLines(fullPath).Take(40))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                {
                    string title = trimmed[2..].Trim();
                    return title.Length > 0 ? title : fallback;
                }
            }
        }
        catch
        {
            // 标题只是展示用，读不到就用文件名
        }
        return fallback;
    }

    private static string HashBytes(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private Dictionary<Guid, LocalDocEntry> LoadIndex()
    {
        try
        {
            string path = Path.Combine(LocalDirectory, IndexFileName);
            if (File.Exists(path))
            {
                List<LocalDocEntry>? list = JsonSerializer.Deserialize<List<LocalDocEntry>>(File.ReadAllText(path));
                if (list is not null)
                {
                    Dictionary<Guid, LocalDocEntry> map = [];
                    foreach (LocalDocEntry entry in list)
                    {
                        map[entry.DocumentId] = entry;
                    }
                    return map;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"读取文档缓存索引失败（视为空索引重建）：{ex.Message}", ex, Source, category: LogCategory.Data);
        }
        return [];
    }

    /// <summary>索引写入：临时名 + 改名覆盖（与文档本体同一原子纪律，掉电不产生坏 JSON）。调用方须持 <see cref="_indexGate"/>。</summary>
    private void WriteIndex()
    {
        try
        {
            Directory.CreateDirectory(LocalDirectory);
            string path = Path.Combine(LocalDirectory, IndexFileName);
            string tmp = path + ".new";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_index.Values.ToArray(), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"写入文档缓存索引失败：{ex.Message}", ex, Source, category: LogCategory.Data);
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using (FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        {
            byte[] hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }

    /// <summary>同步哈希：只给构造期的种子释放用（不能在那儿 sync-over-async 占 UI 线程）。</summary>
    private static string ComputeSha256(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
        byte[] hash = System.Security.Cryptography.SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void TryClearDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    TryDeleteFile(file);
                }
            }
        }
        catch
        {
            // 暂存清理尽力而为
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // 占用中留待下次
        }
    }

    public void Dispose() => _syncGate.Dispose();
}

/// <summary>
/// 本地副本索引条目（<c>manifest.cache.json</c> 的 JSON 形态；record + 全属性，STJ 直接序列化）。
/// </summary>
public sealed record LocalDocEntry(
    Guid DocumentId,
    string Title,
    string? ApplicableVersion,
    string ContentHash,
    long SizeBytes,
    DateTimeOffset UpdatedAt,
    string FileName,
    /// <summary>内置种子（未被服务端收编前独立成行，不参与陈旧清理）。</summary>
    bool IsBuiltInSeed)
{
    /// <summary>该副本是否可内嵌渲染（Markdown/文本族）；不入索引 JSON，只为 UI 服务。</summary>
    [JsonIgnore]
    public bool IsInlineViewable => DocumentSyncService.IsInlineViewable(FileName);

    /// <summary>hash 短展示（前 8 位），列表行提示用；不入索引 JSON。</summary>
    [JsonIgnore]
    public string ShortHash => ContentHash.Length >= 8 ? ContentHash[..8] : ContentHash;
}

/// <summary>一次增量同步的结果汇总。</summary>
public sealed class DocSyncSummary
{
    /// <summary>本次实际下载并替换成功的文档数。</summary>
    public int Downloaded { get; set; }

    /// <summary>hash 未变化跳过的文档数。</summary>
    public int Skipped { get; set; }

    /// <summary>下载或校验失败的文档数。</summary>
    public int Failed { get; set; }

    /// <summary>服务端已删除、本地同步清理的文档数。</summary>
    public int Removed { get; set; }

    /// <summary>首个失败原因（部分失败时给 UI 的提示语）。</summary>
    public string? FirstError { get; set; }

    /// <summary>是否“什么都没发生”（全跳过且无清理）——UI 报“已是最新”。</summary>
    public bool IsNoChange => Downloaded == 0 && Failed == 0 && Removed == 0;
}

/// <summary>同步结果：成功（含“无变化”）/ 失败（含离线、清单不可用）。</summary>
public sealed record DocSyncOutcome(bool Success, string? ErrorMessage, DocSyncSummary Summary);

/// <summary>在线查看结果：校验过的本地缓存路径（Markdown/文本可内嵌渲染，其余由调用方交系统程序打开）。</summary>
public sealed record OnlinePreview(bool Success, string? FilePath, string? ErrorMessage);
