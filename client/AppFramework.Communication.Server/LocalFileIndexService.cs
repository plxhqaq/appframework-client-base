using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Server.Shared.Contracts;

namespace AppFramework.Communication.Server;

/// <summary>
/// 本地文件索引与差异计算（需求 2/5，content-addressed 比对的事实源）。
/// <para>
/// 扫描安装根 <c>{app}</c> 下"目标清单涉及的文件集"，产出 <c>path → (sha256,size,mtimeUtc)</c>，
/// 缓存到 <c>{app}\Temp\update-index.json</c>：以 (size,mtime) 快速判定未变以跳过重算（自包含运行时文件稳定，缓存命中即免全量哈希）。
/// 差异 = 目标清单中"本地不存在 OR size 不符 OR sha256 不符"的项 ∪（本地应用文件集内、目标无 → 需删除项）。
/// </para>
/// <para>
/// 安全边界：删除候选只覆盖应用文件集，天然排除 <see cref="ProtectedDirNames"/>（Data/Temp/Updater/Uninstall 等持久或特殊目录，
/// 以及安装器解压维护的 adb/），
/// 并显式排除 <see cref="ProtectedTopLevelFileNames"/>（安装器写的顶层侧载：产品身份/数据目录/已装清单），
/// 绝不触碰用户运行数据与产品身份；无缓存或缓存损坏时回退全量重扫，不影响正确性只影响性能。
/// </para>
/// </summary>
public sealed class LocalFileIndexService
{
    private const string Source = "LocalFileIndex";
    private const int ChunkSize = 81920;

    /// <summary>清单路径归一 + 大小写不敏感的比较器（跨端约定 posix 分隔）。</summary>
    private static readonly StringComparer PathKeyComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// 删除候选扫描时必须排除的顶层目录（相对 <c>{app}</c>，大小写不敏感）：
    /// 持久数据、临时区、更新器自身、卸载信息目录，以及安装器维护的 <c>adb</c>
    /// （<c>platform-tools.zip</c> 解压摊平到 <c>{app}\adb</c>，不在发布载荷清单里 ——
    /// 当旧文件删掉会让增量更新后现场 adb 不可用）。增量更新只换应用文件集。
    /// </summary>
    private static readonly string[] ProtectedDirNames = ["Data", "Temp", "Updater", "Uninstall", "adb"];

    /// <summary>
    /// 删除候选扫描时必须排除的 <c>{app}</c> 顶层侧载文件（安装器写入、发布载荷清单里没有）。
    /// <para>
    /// 严重 bug 防线：这些文件若被当成“本地有/目标无”的旧文件删除，<see cref="AppBranchIdentity"/>
    /// 会丢失侧载里的产品身份键（带 <c>-lic</c>），回退到程序集内嵌 <c>BranchFamily</c>=家族（<c>torque</c>，不含 -lic）
    /// → 授权版就地降级成非授权外观：产品名去掉「（授权版）」、关于页授权区隐藏、配置目录由
    /// <c>%LocalAppData%\AppFramework\{family}-lic\Config</c> 切到 <c>...\{family}\Config</c>（旧授权缓存随之“消失”）。
    /// 与引导器 <c>SidecarComparer.IsProtectedAppPath</c> 同口径（引导器换分支清理本就不碰这三份侧载）。
    /// </para>
    /// </summary>
    private static readonly string[] ProtectedTopLevelFileNames =
    [
        InstallerBranchSelection.VersionBranchFileName,          // VersionBranch.json：产品身份侧载（含 -lic）
        InstallerDataLocations.DataLocationsFileName,            // DataLocations.json：安装期数据目录侧载
        InstallerBranchSelection.InstalledManifestFileName,      // installed-manifest.json：引导器换分支清理用的已装清单
    ];

    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _appRoot;
    private readonly string _cachePath;

    /// <param name="appRoot">安装根（缺省取 <see cref="AppPathPlaceholder.AppRootDirectory"/>，单文件发布亦正确）。</param>
    /// <param name="cacheFilePath">索引缓存文件路径（缺省 <c>{app}\Temp\update-index.json</c>；测试可注入临时路径以隔离）。</param>
    public LocalFileIndexService(string? appRoot = null, string? cacheFilePath = null)
    {
        _appRoot = appRoot ?? AppPathPlaceholder.AppRootDirectory;
        _cachePath = cacheFilePath ?? Path.Combine(AppPathPlaceholder.TempRootDirectory, "update-index.json");
    }

    /// <summary>索引缓存文件路径（临时区，可随时清理）。</summary>
    public string CacheFilePath => _cachePath;

    /// <summary>
    /// 计算本机现状与目标清单的差异。
    /// </summary>
    /// <param name="manifest">目标版本全文件清单（服务端下发）。</param>
    /// <param name="ct">取消令牌。</param>
    public UpdateDiff ComputeDiff(UpdateManifestDto manifest, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Dictionary<string, CachedEntry> cache = LoadCache();

        var download = new List<UpdateManifestEntry>();
        foreach (UpdateManifestEntry entry in manifest.Entries)
        {
            ct.ThrowIfCancellationRequested();
            // 受保护目录（首要的是 Updater/）不参与差异下载：更新器 exe 正被运行中的进程占用，
            // 换文件阶段去移动它必然失败并回滚。它由“更新器分发通道”（DownloadUpdaterAsync，
            // 更新器空闲时替换）单独维护，见 TryIncrementalUpdateAsync 第 1 步。
            if (IsProtectedPath(entry.Path))
            {
                continue;
            }

            string key = NormalizeKey(entry.Path);
            string fullPath = Path.Combine(_appRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar));

            LocalFileState state = ResolveLocalState(fullPath, entry, cache.GetValueOrDefault(key), ct);

            // 缺失 / 大小不符 / 哈希不符 → 需下载（含缓存判定"变了"的情形）
            if (!state.Exists || state.Size != entry.Size
                || !string.Equals(state.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                download.Add(entry);
            }
        }

        List<string> deleteCandidates = ComputeDeleteCandidates(manifest, cache, ct);
        // 本轮重算出的新哈希并回缓存：下次扫描即可命中 (size,mtime) 跳过重复哈希
        FlushDirtyIntoCache();
        return new UpdateDiff(download, deleteCandidates);
    }

    /// <summary>
    /// 把目标清单落地后的索引写回缓存（换文件成功、应用重启后可复用，避免下次重复哈希）。
    /// 仅缓存目标清单涉及的路径条目，不引入额外扫描。
    /// </summary>
    public void SaveCacheFromManifest(UpdateManifestDto manifest, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var cache = new Dictionary<string, CachedEntry>(PathKeyComparer);
        foreach (UpdateManifestEntry entry in manifest.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string fullPath = Path.Combine(_appRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                continue;
            }
            FileInfo fi = new(fullPath);
            cache[NormalizeKey(entry.Path)] = new CachedEntry
            {
                Size = fi.Length,
                MTimeUtc = fi.LastWriteTimeUtc.ToString("O"),
                Sha256 = entry.Sha256, // 目标清单哈希即换文件后本机哈希
            };
        }
        WriteCache(cache);
    }

    /// <summary>
    /// 清单条目是否落在 <see cref="ProtectedDirNames"/> 之下（按顶层目录名判断，大小写/分隔符不敏感）。
    /// 删除候选侧由 <see cref="EnumerateAppFiles"/> 剪枝天然排除；此处管的是“目标清单里出现的受保护项”。
    /// </summary>
    private static bool IsProtectedPath(string path)
    {
        string normalized = NormalizeKey(path);
        int slash = normalized.IndexOf('/');
        if (slash <= 0)
        {
            return false;
        }
        string root = normalized[..slash];
        foreach (string protectedName in ProtectedDirNames)
        {
            if (string.Equals(root, protectedName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 删除候选 = 扫描应用文件集（排除 <see cref="ProtectedDirNames"/>）中，目标清单里不存在的路径。
    /// 保守：清单为空时返回空集（绝不因异常清单大面积删除）。
    /// </summary>
    private List<string> ComputeDeleteCandidates(UpdateManifestDto manifest, Dictionary<string, CachedEntry> cache, CancellationToken ct)
    {
        if (manifest.Entries.Length == 0)
        {
            return [];
        }

        var targetSet = new HashSet<string>(manifest.Entries.Select(e => NormalizeKey(e.Path)), PathKeyComparer);
        var deletes = new List<string>();

        foreach (string file in EnumerateAppFiles(ct))
        {
            ct.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(_appRoot, file).Replace('\\', '/');
            // 顶层侧载（身份/数据目录/已装清单）不是载荷文件，绝不进删除候选：
            // 一旦删掉，产品身份从 {family}-lic 回退成 {family}，授权版会被就地降级成非授权外观。
            if (IsProtectedTopLevelFile(relative))
            {
                continue;
            }
            if (!targetSet.Contains(NormalizeKey(relative)))
            {
                deletes.Add(relative);
            }
        }
        _ = cache; // 删除判定不依赖哈希（按路径集合差异），保留形参以统一入口
        return deletes;
    }

    /// <summary>枚举应用文件集：{app} 下所有文件，剪除受保护顶层目录。</summary>
    private IEnumerable<string> EnumerateAppFiles(CancellationToken ct)
    {
        if (!Directory.Exists(_appRoot))
        {
            yield break;
        }

        var protectedRoots = new HashSet<string>(
            ProtectedDirNames.Select(p => Path.Combine(_appRoot, p).TrimEnd(Path.DirectorySeparatorChar)),
            PathKeyComparer);

        var stack = new Stack<string>();
        stack.Push(_appRoot);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = stack.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir);
            }
            catch (Exception)
            {
                continue; // 单目录不可读不影响整体（保守跳过）
            }
            foreach (string f in files)
            {
                yield return f;
            }

            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                string normalized = sub.TrimEnd(Path.DirectorySeparatorChar);
                if (IsProtectedRoot(normalized, protectedRoots))
                {
                    continue;
                }
                stack.Push(sub);
            }
        }
    }

    private static bool IsProtectedRoot(string dir, HashSet<string> protectedRoots)
    {
        foreach (string root in protectedRoots)
        {
            if (string.Equals(dir, root, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>是否为 <c>{app}</c> 顶层受保护侧载文件（相对路径不含目录分隔且命中 <see cref="ProtectedTopLevelFileNames"/>）。</summary>
    private static bool IsProtectedTopLevelFile(string relative)
    {
        if (relative.IndexOf('/') >= 0)
        {
            return false; // 仅顶层文件参与本判据（子目录文件由 EnumerateAppFiles 的目录剪枝处理）
        }
        foreach (string name in ProtectedTopLevelFileNames)
        {
            if (string.Equals(relative, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 解析单个本地文件现状：命中缓存 (size,mtime) 一致 → 复用缓存哈希；否则重扫哈希并回填缓存。
    /// </summary>
    private LocalFileState ResolveLocalState(string fullPath, UpdateManifestEntry entry, CachedEntry? cached, CancellationToken ct)
    {
        if (!File.Exists(fullPath))
        {
            return new LocalFileState(false, 0, null);
        }

        FileInfo fi = new(fullPath);
        long size = fi.Length;
        DateTime mtime = fi.LastWriteTimeUtc;

        // 缓存命中：size 与 mtime 都不变 → 直接复用哈希（性能视角：跳过稳定运行时文件的重复哈希）
        if (cached is not null && cached.Size == size && TryParseMTime(cached.MTimeUtc, out DateTime cachedMTime) && cachedMTime == mtime)
        {
            return new LocalFileState(true, size, cached.Sha256);
        }

        // 命中失败/无缓存：重算哈希（size 已符合目标则算完可用于精确比对）
        string sha = ComputeSha256(fullPath, ct);
        UpdateCacheEntry(entry.Path, size, mtime, sha);
        return new LocalFileState(true, size, sha);
    }

    private readonly Dictionary<string, CachedEntry> _dirtyCache = new(PathKeyComparer);

    private void UpdateCacheEntry(string path, long size, DateTime mtimeUtc, string sha)
    {
        _dirtyCache[NormalizeKey(path)] = new CachedEntry
        {
            Size = size,
            MTimeUtc = mtimeUtc.ToString("O"),
            Sha256 = sha,
        };
    }

    private Dictionary<string, CachedEntry> LoadCache()
    {
        _dirtyCache.Clear();
        try
        {
            if (File.Exists(_cachePath))
            {
                string text = File.ReadAllText(_cachePath);
                List<CacheRecord>? records = JsonSerializer.Deserialize<List<CacheRecord>>(text, CacheJson);
                if (records is not null)
                {
                    var map = new Dictionary<string, CachedEntry>(PathKeyComparer);
                    foreach (CacheRecord r in records)
                    {
                        if (!string.IsNullOrEmpty(r.Path))
                        {
                            map[NormalizeKey(r.Path)] = new CachedEntry { Size = r.Size, MTimeUtc = r.MTimeUtc, Sha256 = r.Sha256 };
                        }
                    }
                    return map;
                }
            }
        }
        catch (Exception ex)
        {
            AppFramework.Core.LogHelper.AppLogger.Warn($"读取本地文件索引缓存失败（回退全量重扫）：{ex.Message}", Source, category: LogCategory.External);
        }
        return new Dictionary<string, CachedEntry>(PathKeyComparer);
    }

    private void WriteCache(Dictionary<string, CachedEntry> merged)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var records = merged.Select(kv => new CacheRecord { Path = kv.Key, Size = kv.Value.Size, MTimeUtc = kv.Value.MTimeUtc, Sha256 = kv.Value.Sha256 }).ToList();
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(records, CacheJson));
        }
        catch (Exception ex)
        {
            AppFramework.Core.LogHelper.AppLogger.Warn($"写入本地文件索引缓存失败（不影响正确性）：{ex.Message}", Source, category: LogCategory.External);
        }
    }

    /// <summary>把内存中增量重算的条目并回缓存文件（保留既有其它条目）。</summary>
    internal void FlushDirtyIntoCache()
    {
        if (_dirtyCache.Count == 0)
        {
            return;
        }
        Dictionary<string, CachedEntry> existing = LoadCacheWithoutReset();
        foreach (KeyValuePair<string, CachedEntry> kv in _dirtyCache)
        {
            existing[kv.Key] = kv.Value;
        }
        WriteCache(existing);
    }

    private Dictionary<string, CachedEntry> LoadCacheWithoutReset()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                var records = JsonSerializer.Deserialize<List<CacheRecord>>(File.ReadAllText(_cachePath), CacheJson);
                var map = new Dictionary<string, CachedEntry>(PathKeyComparer);
                foreach (CacheRecord? r in records ?? [])
                {
                    if (r is not null && !string.IsNullOrEmpty(r.Path))
                    {
                        map[NormalizeKey(r.Path)] = new CachedEntry { Size = r.Size, MTimeUtc = r.MTimeUtc, Sha256 = r.Sha256 };
                    }
                }
                return map;
            }
        }
        catch
        {
            // 忽略：返回空表，稍后重写
        }
        return new Dictionary<string, CachedEntry>(PathKeyComparer);
    }

    private static bool TryParseMTime(string? raw, out DateTime utc)
    {
        if (DateTime.TryParse(raw, null, System.Globalization.DateTimeStyles.RoundtripKind, out utc))
        {
            utc = utc.ToUniversalTime();
            return true;
        }
        utc = default;
        return false;
    }

    private static string ComputeSha256(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, useAsync: true);
        using SHA256 sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(stream);
        ct.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>清单/缓存路径归一为可比对的 key（posix 分隔、去前导 ./ 、小写不敏感由 comparer 承担）。</summary>
    internal static string NormalizeKey(string path) => path.Replace('\\', '/').TrimStart("./".ToCharArray());

    private sealed class LocalFileState
    {
        public LocalFileState(bool exists, long size, string? sha256)
        {
            Exists = exists;
            Size = size;
            Sha256 = sha256;
        }

        public bool Exists { get; }
        public long Size { get; }
        public string? Sha256 { get; }
    }

    private sealed class CachedEntry
    {
        public long Size { get; set; }
        public string? MTimeUtc { get; set; }
        public string? Sha256 { get; set; }
    }

    private sealed class CacheRecord
    {
        public string? Path { get; set; }
        public long Size { get; set; }
        public string? MTimeUtc { get; set; }
        public string? Sha256 { get; set; }
    }
}

/// <summary>本机现状 vs 目标清单的差异结果。</summary>
/// <param name="DownloadEntries">需要下载/覆盖的目标条目（本地缺失或哈希/大小不符）。</param>
/// <param name="DeleteRelativePaths">需要删除的相对路径（本地应用文件集内、目标无；已排除 Data/Temp/Updater）。</param>
public readonly record struct UpdateDiff(
    IReadOnlyList<UpdateManifestEntry> DownloadEntries,
    IReadOnlyList<string> DeleteRelativePaths)
{
    /// <summary>差异为空 → 视为已是最新（防误报，不触发任何换文件）。</summary>
    public bool IsEmpty => DownloadEntries.Count == 0 && DeleteRelativePaths.Count == 0;

    /// <summary>
    /// 由目标清单派生<b>暂存清单</b>（写入 <c>{staged}\manifest.json</c> 的内容）：只保留真要换的条目。
    /// <para>
    /// 更新器契约里的 manifest 描述的是“暂存目录中待落地的文件集”，而暂存里只有差异文件；
    /// 直接把服务端下发的全量清单（可达数百条）写进去，会让更新器要求本地未变的文件也在暂存里，
    /// 每次增量都在预校验报“暂存缺文件”而整体失败。版本号因此原样不动。
    /// </para>
    /// </summary>
    public UpdateManifestDto BuildStagedManifest(UpdateManifestDto target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target with { Entries = [.. DownloadEntries] };
    }
}
