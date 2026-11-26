using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AppFramework.Core.Licensing;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;

namespace AppFramework.Services.Licensing;

/// <summary>
/// 授权缓存的本地存储（<c>license.bin</c> + <c>license.key</c> + <c>license.state</c>）。
/// <para>
/// <b>为什么不用 ConfigManager</b>：配置是给人看的 JSON，手改成"未过期"就等于没有授权。
/// 这里改成二进制容器 + 本地 HMAC，密钥由 DPAPI（当前用户）保护，普通改文件直接失效。
/// </para>
/// <para>
/// <b>三个文件各管一件事</b>：
/// <list type="bullet">
/// <item><c>license.bin</c>：<see cref="LicenseCacheDocument"/> 的 HMAC 容器（快照/离线码原文 + 时间锚点）；</item>
/// <item><c>license.key</c>：32 字节 HMAC 密钥，DPAPI 加密后落盘；换用户/换机解不开就重建（旧 bin 自然失效）；</item>
/// <item><c>license.state</c>：DPAPI 加密的时间锚点副本，每次保存同写，加载时与 bin 内锚点**取较大值**
///       —— 单独把旧的 <c>license.bin</c> 拷回来不能让"见过的最晚时间"倒退。</item>
/// <item><c>%ProgramData%\AppFramework\Licensing\anchor.dat</c>：同一份锚点的**机器级**副本
///       （DPAPI <see cref="DataProtectionScope.LocalMachine"/>），与产品身份、配置目录无关。
///       作用：产品身份被侧载/重装引到另一个目录、或整目录快照还原，都不得把回拨高水位重置。
///       它只是提高门槛，不是绝对防护：管理员清掉所有本地痕迹后仍以联网判定为准。</item>
/// </list>
/// </para>
/// <para>
/// 目录取 <see cref="AppBranchIdentity.ConfigDirectory"/>：与配置同根、按产品身份键隔离，
/// 因此带授权版（<c>full-lic</c>）与不带授权版（<c>full</c>）的授权缓存天然互不干扰。
/// </para>
/// <para>
/// <b>失败策略</b>：缺失/损坏/HMAC 不符一律返回空缓存 + 记 Warn，绝不抛——缓存问题不得阻断启动
/// （降级后由离线码或首启宽限兜住）。
/// </para>
/// </summary>
public sealed class LicenseCacheStore
{
    private const string Source = "License";
    private const int HmacKeyLength = 32;
    private const int MaxAttempts = 3;

    /// <summary>机器级锚点的固定落点（<c>%ProgramData%\AppFramework\Licensing\anchor.dat</c>）。</summary>
    private const string MachineAnchorFolderName = "AppFramework";
    private const string MachineAnchorSubFolderName = "Licensing";
    private const string MachineAnchorFileName = "anchor.dat";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>进程内串行化 Load/Save/Update（替代原先 IConfigManager.UpdateAsync 的读改写语义）。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly string _binPath;
    private readonly string _keyPath;
    private readonly string _statePath;
    private readonly string _machineAnchorPath;
    private readonly string _legacyJsonPath;

    private bool _legacyCleaned;
    private int _writeCount;

    /// <summary>按当前产品身份键（<see cref="AppBranchIdentity.Current"/>）的配置目录落盘。</summary>
    public LicenseCacheStore()
        : this(AppBranchIdentity.ConfigDirectory)
    {
    }

    /// <summary>指定目录（便于自检/单测缝）：目录不存在时首次写入自动创建。</summary>
    /// <param name="machineAnchorPath">
    /// 机器级锚点文件路径；<c>null</c>/空白 = 默认 <c>%ProgramData%\AppFramework\Licensing\anchor.dat</c>。
    /// 单测必须显式指定临时路径：否则会读写真实机器锚点（跨用例串扰，且污染本机）。
    /// </param>
    public LicenseCacheStore(string directory, string? machineAnchorPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _binPath = Path.Combine(directory, "license.bin");
        _keyPath = Path.Combine(directory, "license.key");
        _statePath = Path.Combine(directory, "license.state");
        _machineAnchorPath = string.IsNullOrWhiteSpace(machineAnchorPath)
            ? DefaultMachineAnchorPath
            : machineAnchorPath;
        _legacyJsonPath = Path.Combine(directory, "LicenseCache.json");
    }

    /// <summary>默认机器级锚点路径（<c>%ProgramData%\AppFramework\Licensing\anchor.dat</c>）。</summary>
    private static string DefaultMachineAnchorPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        MachineAnchorFolderName,
        MachineAnchorSubFolderName,
        MachineAnchorFileName);

    /// <summary>
    /// 读取缓存。永不返回 null：文件缺失/损坏（含 HMAC 不符）时返回空文档，
    /// 由调用方按"从未授权/无锚点"降级。
    /// </summary>
    public async Task<LicenseCacheDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return LoadCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>整体覆盖写入（对应原 <c>UpdateAsync&lt;LicenseCache&gt;(target =&gt; CopyCache(...))</c>）。</summary>
    public async Task SaveAsync(LicenseCacheDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SaveCore(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>读-改-写（在同一把进程内锁里完成，天然原子）。</summary>
    public async Task UpdateAsync(Action<LicenseCacheDocument> mutate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            LicenseCacheDocument document = LoadCore();
            mutate(document);
            SaveCore(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    private LicenseCacheDocument LoadCore()
    {
        CleanupLegacyJsonOnce();

        LicenseCacheDocument? document = null;
        if (TryGetOrCreateHmacKey(out byte[] key))
        {
            try
            {
                if (File.Exists(_binPath))
                {
                    byte[] raw = File.ReadAllBytes(_binPath);
                    if (LicenseCacheBinaryCodec.TryDecode(raw, key, out LicenseCacheDocument? decoded))
                    {
                        document = decoded;
                    }
                    else
                    {
                        AppLogger.Warn(
                            "授权缓存文件校验失败（被手工改动、由另一台机拷贝、或密钥已重建），本次按无缓存处理。",
                            Source,
                            category: LogCategory.Security);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn("授权缓存读取失败（按无缓存处理）：" + ex.Message, Source, category: LogCategory.Security);
            }
        }

        document ??= new LicenseCacheDocument();
        ApplyStateAnchor(document);
        return document;
    }

    private void SaveCore(LicenseCacheDocument document)
    {
        if (!TryGetOrCreateHmacKey(out byte[] key))
        {
            return;
        }

        try
        {
            byte[] bytes = LicenseCacheBinaryCodec.Encode(document, key);
            WriteAtomic(_binPath, bytes);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            // 写失败不影响本次判定（内存里的判定结果照用）；bin 没落盘就不写 state，避免锚点与内容脱节
            AppLogger.Warn("授权缓存写入失败（不影响本次判定）：" + ex.Message, Source, category: LogCategory.Security);
            return;
        }

        WriteStateAnchor(document);
    }

    /// <summary>
    /// 时间锚点双写：
    /// <list type="number">
    /// <item><c>license.state</c>（与 <c>license.bin</c> 同目录，<see cref="DataProtectionScope.CurrentUser"/>）：
    ///       修掉"把旧的 license.bin 拷回来"这种回滚——只要 state 还在，<c>MaxSeenLocalUtc</c> 就不会倒退。</item>
    /// <item>机器级副本（<c>%ProgramData%</c>，<see cref="DataProtectionScope.LocalMachine"/>）：
    ///       修掉"换产品身份目录 / 整目录快照还原"这种更高一层的回滚——锚点不跟着配置目录走。</item>
    /// </list>
    /// 两份各自 try/catch：任一写不进（权限/杀软/无 DPAPI）只记 Warn，绝不影响本次判定。
    /// </summary>
    private void WriteStateAnchor(LicenseCacheDocument document)
    {
        LicenseAnchor anchor = new()
        {
            MaxSeenLocalUtc = document.MaxSeenLocalUtc,
            LastServerTimeUtc = document.LastServerTimeUtc,
            LastLocalUtc = document.LastLocalUtc,
            WriteCount = _writeCount + 1,
        };

        TryWriteAnchor(
            _statePath,
            anchor,
            DataProtectionScope.CurrentUser,
            "授权缓存锚点写入失败（下次启动仍以 bin 内锚点为准）");
        TryWriteAnchor(
            _machineAnchorPath,
            anchor,
            DataProtectionScope.LocalMachine,
            "授权缓存机器级锚点写入失败（仍以 license.state / bin 内锚点为准）");

        _writeCount = anchor.WriteCount;
    }

    private static void TryWriteAnchor(string path, LicenseAnchor anchor, DataProtectionScope scope, string failureMessage)
    {
        try
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(anchor, Json);
            WriteAtomic(path, ProtectedData.Protect(json, null, scope));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
        {
            AppLogger.Warn(failureMessage + "：" + ex.Message, Source, category: LogCategory.Security);
        }
    }

    /// <summary>
    /// 三源合并：<c>license.bin</c> 内字段 / <c>license.state</c> / 机器级副本，逐项取最大（见 <see cref="LicenseAnchorMerge"/>）。
    /// 只增不减——迟到的旧数据永远无法把"见过的最晚时间"或"在线锚点对"拉回去。
    /// </summary>
    private void ApplyStateAnchor(LicenseCacheDocument document)
    {
        LicenseAnchor? member = ReadAnchor(
            _statePath,
            DataProtectionScope.CurrentUser,
            "授权缓存锚点读取失败（按无锚点处理）");
        LicenseAnchor? machine = ReadAnchor(
            _machineAnchorPath,
            DataProtectionScope.LocalMachine,
            "授权缓存机器级锚点读取失败（按无锚点处理）");

        LicenseAnchorMerge.Apply(document, member, machine);
        _writeCount = LicenseAnchorMerge.MaxWriteCount(_writeCount, member, machine);
    }

    private static LicenseAnchor? ReadAnchor(string path, DataProtectionScope scope, string failureMessage)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            byte[] protectedBytes = File.ReadAllBytes(path);
            byte[] json = ProtectedData.Unprotect(protectedBytes, null, scope);
            return JsonSerializer.Deserialize<LicenseAnchor>(json, Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or NotSupportedException or JsonException)
        {
            AppLogger.Warn(failureMessage + "：" + ex.Message, Source, category: LogCategory.Security);
            return null;
        }
    }

    /// <summary>
    /// 取或建 HMAC 密钥。DPAPI 解不开（换了 Windows 用户/换了机器/被手改）时按"无密钥"处理并重建：
    /// 旧 <c>license.bin</c> 随之失效，降级到离线码/首启宽限，不影响正常使用。
    /// </summary>
    private bool TryGetOrCreateHmacKey(out byte[] key)
    {
        if (File.Exists(_keyPath))
        {
            try
            {
                byte[] plain = ProtectedData.Unprotect(
                    File.ReadAllBytes(_keyPath), null, DataProtectionScope.CurrentUser);
                if (plain.Length == HmacKeyLength)
                {
                    key = plain;
                    return true;
                }

                AppLogger.Warn("授权缓存密钥长度异常，已重建（旧缓存随之失效）。", Source, category: LogCategory.Security);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
            {
                AppLogger.Warn("授权缓存密钥无法解密（换用户/换机/被改？），已重建（旧缓存随之失效）。", Source, category: LogCategory.Security);
            }
        }

        key = RandomNumberGenerator.GetBytes(HmacKeyLength);
        try
        {
            WriteAtomic(_keyPath, ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
        {
            // 落盘失败：本次进程内仍可用（下次启动会重建密钥并使本次缓存失效），不阻断
            AppLogger.Warn("授权缓存密钥写入失败（本次仍可判定，重启后缓存失效）：" + ex.Message, Source, category: LogCategory.Security);
        }

        return true;
    }

    /// <summary>
    /// 方案 §12.1：不做旧 JSON 迁移（当前尚无已部署现场），发现遗留 <c>LicenseCache.json</c> 直接删除。
    /// </summary>
    private void CleanupLegacyJsonOnce()
    {
        if (_legacyCleaned)
        {
            return;
        }

        _legacyCleaned = true;
        try
        {
            if (File.Exists(_legacyJsonPath))
            {
                File.Delete(_legacyJsonPath);
                AppLogger.Info("已删除遗留的授权缓存 JSON（已改为二进制存储，旧格式不再读取）。", Source);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("删除遗留授权缓存 JSON 失败（不影响启动）：" + ex.Message, Source);
        }
    }

    /// <summary>
    /// 原子写：先写 <c>.tmp</c> 再 <see cref="File.Replace(string, string, string?)"/> 切换，
    /// 中途断电不会留下半截文件；占用/权限抖动时重试 3 次（杀软扫描是常见短暂占用源）。
    /// </summary>
    private static void WriteAtomic(string path, byte[] bytes)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 临时文件名带进程号：机器级锚点会被同机多个产品身份（full / full-lic …）同时写，
        // 共用同一个 .tmp 会相互覆盖并抛 IOException；同目录改名才能保证原子切换。
        string temp = path + "." + Environment.ProcessId + ".tmp";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path))
                {
                    File.Replace(temp, path, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(temp, path);
                }

                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50 * attempt);
            }
        }
    }
}
