using System.IO;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Licensing;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Licensing;
using PlatformLicenseSnapshotPayload = global::Platform.Contracts.Licensing.LicenseSnapshotPayload;
using PlatformLicenseStatusResponse = global::Platform.Contracts.Licensing.LicenseStatusResponse;
using PlatformOfflineLicenseCodeContent = global::Platform.Contracts.Licensing.OfflineLicenseCodeContent;

namespace AppFramework.Services.Licensing;

/// <summary>
/// 软件授权业务服务：平台在线快照 + 平台离线授权码 + 时间锚点，按“客户端唯一真相”的口径算出最终判定。
/// <para>
/// <b>信任锚</b>：只认安装包注入的公钥（<see cref="LicenseToken.GetTrustedPublicKeys"/>）验过的
/// 平台 AFLIC2 快照；响应里的 <c>TrustedKeys</c> 一律忽略（明文 HTTP 下响应可被替换）。
/// 快照 keyId 必须落在内置公钥集合中，否则按 <see cref="LicenseGuardStatus.Unmanaged"/> 处理并提示升级
/// （方案 D11：避免一次换钥把存量现场锁死）。
/// </para>
/// <para>
/// <b>合并规则</b>（现场可能同时存在两种来源，任何一方都不得默默抹掉另一方）：
/// <list type="number">
/// <item>服务端 <c>revoked</c> → 直接锁定（管理端意志最高，离线码也不能推翻）。</item>
/// <item>服务端 <c>active</c> → 与有效离线码取到期日**较晚者**（在线短试用不得覆盖已付费的离线授权）。</item>
/// <item>服务端 <c>unlicensed</c>（服务端不知道这台离线机，或该授权被「仅在线注销」）→ 不覆盖有效离线码。</item>
/// <item>服务端 <c>unmanaged</c> → 不限制（与是否有离线码无关）。</item>
/// <item>离线/请求失败 → 用缓存快照或离线码按时间锚点推算。</item>
/// <item>两种来源都没有 → 直接锁定（从未授权即锁定，不再有“首次运行本地缓冲期”：
/// 那种缓冲期只活在本机 Config 目录的 license.bin/license.state 里，删掉三个文件就能无限续期）。</item>
/// </list>
/// </para>
/// <para>
/// <b>时间可信</b>：在线成功时以服务端时间为锚点写入缓存（<see cref="LicenseCacheStore"/> 的
/// <c>license.bin</c>）；离线时判定时间 = 服务端锚点 + 本地单调增量，并要求本地时间不低于
/// 历史最大值太多（回拨即锁定）。时钟回拨锁定会在下一次在线成功时自动解除，避免客户正确校时后被永久锁死。
/// </para>
/// </summary>
public sealed class LicenseService : ILicenseService
{
    private const string Source = "License";

    /// <summary>
    /// 离线码签发时间容差：签发时间晚于本机“现在”超过这个小时数，就按系统时钟被调回处理。
    /// 录码时与判定时共用同一口子，避免两处口径漂移。
    /// </summary>
    private const int FutureIssuedToleranceHours = 24;

    private readonly LicenseClient _client;
    private readonly IConfigManager _configManager;
    private readonly LicenseCacheStore _cacheStore;
    private readonly TimeProvider _timeProvider;
    private readonly LicenseStateSource _stateSource;

    /// <summary>串行化刷新：启动校验、监控周期校验、设置页手动刷新可能同时发生。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LicenseService(LicenseClient client, IConfigManager configManager, LicenseCacheStore cacheStore, TimeProvider? timeProvider = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        // 授权缓存走独立二进制存储（HMAC + DPAPI），不再使用 ConfigManager 的 LicenseCache.json
        _cacheStore = cacheStore ?? throw new ArgumentNullException(nameof(cacheStore));
        // 便于单测用 FakeTimeProvider 覆盖在线/离线/过期/宽限/回拨各分支
        _timeProvider = timeProvider ?? TimeProvider.System;
        _stateSource = new LicenseStateSource(LicenseState.Unknown(string.Empty));
    }

    /// <inheritdoc />
    public LicenseState State => _stateSource.Current;

    /// <inheritdoc />
    public IObservable<LicenseState> ObserveState() => _stateSource;

    /// <inheritdoc />
    public string DeviceCode => _client.MachineCode;

    /// <inheritdoc />
    public Task<LicenseState> RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshCoreAsync(online: true, cancellationToken);

    /// <inheritdoc />
    public Task<LicenseState> EvaluateLocalAsync(CancellationToken cancellationToken = default) =>
        RefreshCoreAsync(online: false, cancellationToken);

    /// <summary>
    /// 判定主体。<paramref name="online"/> 为 false 时跳过在线查询（启动路径用，避免开机被 5 秒超时拖住），
    /// 其余合并规则、缓存写入、时间锚点完全一致。
    /// </summary>
    private async Task<LicenseState> RefreshCoreAsync(bool online, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            LicenseSettings settings = _configManager.Get<LicenseSettings>() ?? new LicenseSettings();
            ServerConnectionSettings serverSettings = _configManager.Get<ServerConnectionSettings>() ?? new ServerConnectionSettings();
            LicenseCacheDocument cache = await _cacheStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            DateTimeOffset localNow = _timeProvider.GetUtcNow();

            LicenseQueryResult query = online
                ? await _client.GetStatusAsync(cancellationToken).ConfigureAwait(false)
                : LicenseQueryResult.Unreachable("跳过在线查询（仅本地判定）。");

            PlatformLicenseSnapshotPayload? snapshot = null;
            LicenseStatusKind? serverStatus = null;
            bool unknownServerKey = false;
            DateTimeOffset effectiveNow;
            bool clockTampered = false;

            if (query.Reachable)
            {
                // 在线成功：以服务端时间为权威锚点，顺带解除历史时钟回拨锁定
                effectiveNow = query.ServerTimeUtc;
                cache.LastServerTimeUtc = query.ServerTimeUtc;
                cache.LastLocalUtc = localNow;
                cache.MaxSeenLocalUtc = MaxOf(cache.MaxSeenLocalUtc, localNow);

                PlatformLicenseStatusResponse? response = query.Response;
                if (response is not null && PlatformLicenseContractAdapter.IsUnmanaged(response.Status))
                {
                    // 服务端未启用授权管理：不限制，且不再保留旧的在线快照
                    serverStatus = LicenseStatusKind.Unmanaged;
                    cache.SnapshotToken = null;
                }
                else if (!LicenseToken.IsConfigured)
                {
                    // 本构建未内置公钥：任何快照都无法验签 → Evaluate 统一按 Unmanaged 处理
                }
                else
                {
                    LicenseSnapshotVerification verification = PlatformLicenseContractAdapter.VerifySnapshot(
                        response,
                        LicenseToken.GetTrustedPublicKeys(),
                        serverSettings.AppKey,
                        _client.ProductKey,
                        _client.MachineCode,
                        out PlatformLicenseSnapshotPayload? verified,
                        out string? verifyError);

                    switch (verification)
                    {
                        case LicenseSnapshotVerification.Verified:
                            snapshot = verified;
                            serverStatus = PlatformLicenseContractAdapter.MapStatus(verified!.Status);
                            // 缓存只存原文；读取时重新验签，手改缓存无效
                            cache.SnapshotToken = response!.Snapshot;
                            break;

                        case LicenseSnapshotVerification.UnknownKey:
                            unknownServerKey = true;
                            AppLogger.Warn(
                                "在线授权快照 keyId 与本机内置公钥不一致，按未受管处理（需升级客户端）："
                                + verifyError,
                                Source,
                                category: LogCategory.Security);
                            break;

                        case LicenseSnapshotVerification.Missing:
                            // 服务端明确“本机无授权记录且自动试用不可用”，或该授权被平台「仅在线注销」：
                            // 在线快照作废。离线授权码是另一条来源，规则 3 要求它不被在线 unlicensed 抹掉（判定阶段处理）。
                            cache.SnapshotToken = null;
                            break;

                        case LicenseSnapshotVerification.Invalid:
                            // 验签不过（换钥不匹配/被中间人改写）：忽略本次，保留既有缓存
                            AppLogger.Warn(
                                "在线授权快照验签失败，已忽略本次快照（保留既有缓存判定）：" + verifyError,
                                Source,
                                category: LogCategory.Security);
                            break;
                    }
                }
            }
            else
            {
                effectiveNow = ProjectOfflineNow(cache, localNow);
                clockTampered = IsClockRolledBack(cache, localNow, settings);
                cache.MaxSeenLocalUtc = MaxOf(cache.MaxSeenLocalUtc, localNow);

                // 离线：回落到最近一次在线成功时缓存的签名快照（重新验签，手改缓存无效）。
                // 缺了这一步，在线授权的设备一断网就会被判成“从未授权”，宽限期与“在线优先+离线宽限”的设计直接失效。
                snapshot = LoadCachedSnapshot(cache, serverSettings.AppKey);
                serverStatus = snapshot is null
                    ? null
                    : PlatformLicenseContractAdapter.MapStatus(snapshot.Status);
            }

            if (unknownServerKey)
            {
                LicenseState keyMismatch = new(
                    LicenseGuardStatus.Unmanaged,
                    LicenseOrigin.None,
                    null,
                    null,
                    0,
                    0,
                    DeviceCode,
                    null,
                    L("LIC_Msg_KeyMismatch"),
                    effectiveNow,
                    false)
                {
                    Evaluated = true,
                    OnlineReachable = true,
                    ServerStatus = null,
                };

                await _cacheStore.SaveAsync(cache, cancellationToken).ConfigureAwait(false);
                _stateSource.OnNext(keyMismatch);
                AppLogger.Info(
                    "软件授权判定：Unmanaged（服务端 keyId 与本机内置公钥不一致，等待客户端升级）。",
                    Source,
                    category: LogCategory.Security);
                return keyMismatch;
            }

            PlatformOfflineLicenseCodeContent? offline = LoadVerifiedOfflineLicense(cache, serverSettings.AppKey);

            // 追加回拨判据：离线码是供应商在真实时间签发的，若它的签发时间晚于本机“现在”太多，
            // 说明本机时钟被往回拨过（否则不会看到“未来签发”的证据）。
            // 只在离线路径判：在线时服务端时间是权威，以它为准。
            if (!query.Reachable
                && !clockTampered
                && offline is { } issued
                && issued.IssuedAt > effectiveNow.AddHours(FutureIssuedToleranceHours))
            {
                clockTampered = true;
                AppLogger.Warn(
                    $"离线授权码签发时间 {issued.IssuedAt:yyyy-MM-dd HH:mm}Z 晚于本机推算时间 "
                    + $"{effectiveNow:yyyy-MM-dd HH:mm}Z 超过 {FutureIssuedToleranceHours} 小时，按系统时钟回拨处理。",
                    Source,
                    category: LogCategory.Security);
            }

            LicenseState state = Evaluate(snapshot, serverStatus, offline, settings, effectiveNow, clockTampered) with
            {
                // 判定确实跑完了（启动门禁 fail-closed 只看 CanRun 会把未判定的 Unknown 当放行）
                Evaluated = true,
                // 判定上下文随状态一同下发：界面要区分“服务器断开”与“服务器明确回复吊销”，
                // 后者离线授权码不能推翻（见 Evaluate 规则 1），就不该再摆一个无效的录码入口。
                // 启动路径（online=false）不伪装成“不可达”，给 null。
                OnlineReachable = online ? query.Reachable : null,
                ServerStatus = serverStatus,
                // 查不通时把平台/传输层原文随状态下发：授权窗要能区分“产品键建错”与“真的没网”。
                QueryMessage = online && !query.Reachable ? BlankToNull(query.Message) : null,
            };

            await _cacheStore.SaveAsync(cache, cancellationToken).ConfigureAwait(false);

            _stateSource.OnNext(state);

            AppLogger.Info(
                $"软件授权判定：{state.Status}（来源 {state.Origin}，到期 {(state.NotAfter is { } na ? na.ToLocalTime().ToString("yyyy-MM-dd") : "无")}，"
                + $"剩余 {state.RemainingDays} 天，在线 {(online ? query.Reachable.ToString() : "未查询")}）",
                Source,
                category: LogCategory.Security);

            return state;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 授权校验本身不得成为停产原因：任何内部异常按“保持上次判定”处理
            AppLogger.Error("软件授权校验异常（保持上次判定）：" + ex.Message, ex, Source, category: LogCategory.Security);
            return _stateSource.Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<LicenseApplyResult> ApplyOfflineCodeAsync(string? code, CancellationToken cancellationToken = default)
    {
        ServerConnectionSettings serverSettings = _configManager.Get<ServerConnectionSettings>() ?? new ServerConnectionSettings();
        if (!PlatformLicenseContractAdapter.TryVerifyOfflineCode(
                code,
                LicenseToken.GetTrustedPublicKeys(),
                _client.ProductKey,
                serverSettings.AppKey,
                DeviceCode,
                out PlatformOfflineLicenseCodeContent? license,
                out string? verifyError)
            || license is null)
        {
            if (license is null)
            {
                AppLogger.Warn("离线授权码解析/验签失败：" + verifyError, Source, category: LogCategory.Security);
                return LicenseApplyResult.Fail(State, L("LIC_Apply_Invalid"));
            }

            // 产品键不符：同一台机在别的产品下的授权码不能混用
            // 必须把两个产品键都摆给现场看——否则只报「授权码无效」，会误以为是码抄错/被篡改
            if (!string.Equals(license.ProductKey, _client.ProductKey, StringComparison.Ordinal))
            {
                AppLogger.Warn("离线授权码产品键不符：" + verifyError, Source, category: LogCategory.Security);
                return LicenseApplyResult.Fail(
                    State,
                    L("LIC_Apply_ProductMismatch", license.ProductKey, _client.ProductKey));
            }

            // 应用键不符：同一机器上别的应用的授权码不能混用（AF4 起码里带应用键）
            if (!string.Equals(license.AppKey, serverSettings.AppKey, StringComparison.Ordinal))
            {
                AppLogger.Warn("离线授权码应用键不符：" + verifyError, Source, category: LogCategory.Security);
                return LicenseApplyResult.Fail(
                    State,
                    L("LIC_Apply_AppMismatch", license.AppKey, serverSettings.AppKey));
            }

            // 机器码不符：复制到其它机器一律拒绝（这是离线码唯一的“绑定”手段）
            return LicenseApplyResult.Fail(
                State,
                L("LIC_Apply_MachineMismatch", license.MachineCode, DeviceCode));
        }

        DateTimeOffset localNow = _timeProvider.GetUtcNow();
        // 签发时间明显晚于本机时间（>容差）：本机时钟大概率被调回，先校正再录码
        if (license.IssuedAt > localNow.AddHours(FutureIssuedToleranceHours))
        {
            return LicenseApplyResult.Fail(
                State,
                L("LIC_Apply_FutureIssued", license.IssuedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        }

        LicenseCacheDocument cache = await _cacheStore.LoadAsync(cancellationToken).ConfigureAwait(false);

        // 允许用新码覆盖旧码（含“新码到期日更早”的降级）：录入方是懂行的现场人员，
        // 误贴旧码导致授权变短属于可解释的结果，不再硬拦（否则想换回短授权只能删文件，反而多一条漏洞）。
        PlatformOfflineLicenseCodeContent? previous = LoadVerifiedOfflineLicense(cache, serverSettings.AppKey);
        DateTimeOffset effectiveNow = cache.LastServerTimeUtc is { } server && cache.LastLocalUtc is { } lastLocal
            ? server + (localNow - lastLocal)
            : localNow;
        DateTimeOffset newEnd = license.NotAfter.AddDays(license.GraceDays);
        if (newEnd <= effectiveNow)
        {
            return LicenseApplyResult.Fail(
                State,
                L("LIC_Apply_Expired", license.NotAfter.ToLocalTime().ToString("yyyy-MM-dd")));
        }

        if (previous is not null)
        {
            // 只在日志里留痕：现场排查“授权怎么变短了”时能直接对上两张码
            AppLogger.Info(
                $"离线授权码覆盖：旧到期 {previous.NotAfter.ToLocalTime():yyyy-MM-dd} → 新到期 {license.NotAfter.ToLocalTime():yyyy-MM-dd}。",
                Source,
                category: LogCategory.Security);
        }

        // 只存原文（AF4 整串码）：读取时重新验签并复核应用/产品/机器码，手改缓存无效
        await _cacheStore.UpdateAsync(
            target => target.OfflineLicenseCode = license.RawCode,
            cancellationToken).ConfigureAwait(false);

        AppLogger.Info(
            $"离线授权码已录入：类型 {license.Kind}，到期 {license.NotAfter.ToLocalTime():yyyy-MM-dd}，宽限 {license.GraceDays} 天。",
            Source,
            category: LogCategory.Security);

        LicenseState state = await RefreshAsync(cancellationToken).ConfigureAwait(false);
        return new LicenseApplyResult(
            true,
            state,
            L("LIC_Apply_Success", license.NotAfter.ToLocalTime().ToString("yyyy-MM-dd")));
    }

    /// <inheritdoc />
    public Task<bool> TryMarkDailyNoticeAsync(CancellationToken cancellationToken = default)
    {
        string today = _timeProvider.GetLocalNow().ToString("yyyy-MM-dd");
        bool firstToday = false;
        return MarkAsync();

        async Task<bool> MarkAsync()
        {
            await _cacheStore.UpdateAsync(cache =>
            {
                if (!string.Equals(cache.LastNotifiedDate, today, StringComparison.Ordinal))
                {
                    cache.LastNotifiedDate = today;
                    firstToday = true;
                }
            }, cancellationToken).ConfigureAwait(false);
            return firstToday;
        }
    }

    /// <inheritdoc />
    public async Task<LicenseApplyResult> ImportOfflineCodeFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return LicenseApplyResult.Fail(State, L("LIC_Apply_FileMissing"));
            }

            string text = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            return await ApplyOfflineCodeAsync(text, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("读取离线授权码文件失败：" + ex.Message, ex, Source, category: LogCategory.Security);
            return LicenseApplyResult.Fail(State, L("LIC_Apply_FileReadFailed", ex.Message));
        }
    }

    /// <summary>
    /// 合并在线快照与离线码并给出最终判定。入参只读，纯函数（除读配置/时间外无副作用），便于单测覆盖边界。
    /// </summary>
    private LicenseState Evaluate(
        PlatformLicenseSnapshotPayload? snapshot,
        LicenseStatusKind? fact,
        PlatformOfflineLicenseCodeContent? offline,
        LicenseSettings settings,
        DateTimeOffset effectiveNow,
        bool clockTampered)
    {
        string deviceCode = DeviceCode;

        // 1) 管理端意志最高：吊销直接锁定，离线码不能推翻
        if (fact == LicenseStatusKind.Revoked)
        {
            return new LicenseState(LicenseGuardStatus.Locked, LicenseOrigin.Online, KindOf(snapshot), snapshot?.NotAfter,
                snapshot?.GraceDays ?? 0, 0, deviceCode, BlankToNull(snapshot?.LicenseNo), L("LIC_Msg_Revoked"), effectiveNow, false);
        }

        // 老平台还有“暂停”事实态；平台 v1 不再签发，保留分支只为兼容历史缓存
        if (fact == LicenseStatusKind.Suspended)
        {
            return new LicenseState(LicenseGuardStatus.Locked, LicenseOrigin.Online, KindOf(snapshot), snapshot?.NotAfter,
                snapshot?.GraceDays ?? 0, 0, deviceCode, BlankToNull(snapshot?.LicenseNo), L("LIC_Msg_Suspended"), effectiveNow, false);
        }

        // 4) 服务端未启用授权管理：不限制（与是否有离线码无关）
        if (fact == LicenseStatusKind.Unmanaged)
        {
            return new LicenseState(LicenseGuardStatus.Unmanaged, LicenseOrigin.None, null, null, 0, 0, deviceCode,
                null, L("LIC_Msg_Unmanaged"), effectiveNow, false);
        }

        // 本客户端未内置公钥 = 本构建未启用授权校验（换钥必须发版，见 LicenseToken 注释）
        if (!LicenseToken.IsConfigured)
        {
            return new LicenseState(LicenseGuardStatus.Unmanaged, LicenseOrigin.None, null, null, 0, 0, deviceCode,
                null, L("LIC_Msg_NoPublicKey"), effectiveNow, false);
        }

        // 2/3) 在线与离线取到期日较晚者；在线 unlicensed（未签发或仅在线注销）时离线码仍生效
        bool useOffline = offline is not null
            && (snapshot is null || fact == LicenseStatusKind.Unlicensed || offline.NotAfter > snapshot.NotAfter);
        DateTimeOffset? notAfter = useOffline ? offline!.NotAfter : snapshot?.NotAfter;
        int graceDays = useOffline ? offline!.GraceDays : snapshot?.GraceDays ?? 0;
        LicenseKind? kind = useOffline ? PlatformLicenseContractAdapter.MapKind(offline!.Kind) : KindOf(snapshot);
        string? licenseNo = BlankToNull(useOffline ? offline!.LicenseNo : snapshot?.LicenseNo);
        LicenseOrigin origin = useOffline
            ? LicenseOrigin.OfflineCode
            : snapshot is not null ? LicenseOrigin.Online : LicenseOrigin.None;

        // 时钟回拨：锁定的同时保留期限信息，供锁定窗展示“校正后即可恢复”
        if (clockTampered)
        {
            return new LicenseState(LicenseGuardStatus.Locked, origin, kind, notAfter, graceDays, 0, deviceCode,
                licenseNo, L("LIC_Msg_ClockTampered"), effectiveNow, true);
        }

        if (notAfter is null)
        {
            // 既无签名快照也无离线码 = 本机从未授权：直接锁定（入口就是锁定窗里的离线码录入/导入）。
            // 这里不能再给“首次运行缓冲期”：那段时间只能落盘在本机 Config 目录，删掉 license.bin/key/state
            // 就会清零重来，等于给了一条“删文件即无限续期”的路。
            return new LicenseState(LicenseGuardStatus.Locked, LicenseOrigin.None, null, null, 0, 0, deviceCode,
                null, L("LIC_Msg_UnlicensedLocked"), effectiveNow, false);
        }

        if (effectiveNow < notAfter.Value)
        {
            int remaining = (int)Math.Ceiling((notAfter.Value - effectiveNow).TotalDays);
            bool expiring = remaining <= Math.Max(1, settings.ExpiringSoonDays);
            return new LicenseState(
                expiring ? LicenseGuardStatus.ExpiringSoon : LicenseGuardStatus.Active,
                origin,
                kind,
                notAfter,
                graceDays,
                remaining,
                deviceCode,
                licenseNo,
                expiring ? L("LIC_Msg_ExpiringSoon", notAfter.Value.ToLocalTime().ToString("yyyy-MM-dd"), remaining) : L("LIC_Msg_Active"),
                effectiveNow,
                false);
        }

        DateTimeOffset graceEnd = notAfter.Value.AddDays(graceDays);
        if (effectiveNow <= graceEnd)
        {
            int remainingGrace = (int)Math.Ceiling((graceEnd - effectiveNow).TotalDays);
            return new LicenseState(LicenseGuardStatus.GracePeriod, origin, kind, notAfter, graceDays, remainingGrace,
                deviceCode, licenseNo, L("LIC_Msg_Grace", notAfter.Value.ToLocalTime().ToString("yyyy-MM-dd"), remainingGrace),
                effectiveNow, false);
        }

        return new LicenseState(LicenseGuardStatus.Locked, origin, kind, notAfter, graceDays, 0, deviceCode, licenseNo,
            L("LIC_Msg_Expired", notAfter.Value.ToLocalTime().ToString("yyyy-MM-dd")), effectiveNow, false);
    }

    /// <summary>读取并**重新验签**缓存里的在线快照（离线判定用；手改缓存即失效）。</summary>
    private PlatformLicenseSnapshotPayload? LoadCachedSnapshot(LicenseCacheDocument cache, string expectedAppKey)
    {
        if (string.IsNullOrWhiteSpace(cache.SnapshotToken))
        {
            return null;
        }

        return PlatformLicenseContractAdapter.TryVerifySnapshotToken(
            cache.SnapshotToken,
            LicenseToken.GetTrustedPublicKeys(),
            expectedAppKey,
            _client.ProductKey,
            DeviceCode,
            out PlatformLicenseSnapshotPayload? payload,
            out _)
            ? payload
            : null;
    }

    /// <summary>读取并**重新验签**缓存里的离线码（解析结果不可单独信任，手改原文即可伪造）。</summary>
    private PlatformOfflineLicenseCodeContent? LoadVerifiedOfflineLicense(LicenseCacheDocument cache, string expectedAppKey)
    {
        if (string.IsNullOrWhiteSpace(cache.OfflineLicenseCode))
        {
            return null;
        }

        return PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            cache.OfflineLicenseCode,
            LicenseToken.GetTrustedPublicKeys(),
            _client.ProductKey,
            expectedAppKey,
            DeviceCode,
            out PlatformOfflineLicenseCodeContent? content,
            out _)
            ? content
            : null;
    }

    private static LicenseKind? KindOf(PlatformLicenseSnapshotPayload? snapshot) =>
        snapshot is null ? null : PlatformLicenseContractAdapter.MapKind(snapshot.Kind);

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// 离线时的判定时间：以服务端锚点为起点，按本地时钟的增量前推。
    /// 无锚点（从未在线成功过）时直接用本机 UTC 时间。
    /// <para>
    /// 入参已由 <see cref="LicenseCacheStore.LoadAsync"/> 做过“bin / license.state / 机器级副本”
    /// 三源取最大，所以换产品身份目录或整目录还原都不会把锚点拉回从前。
    /// </para>
    /// </summary>
    private static DateTimeOffset ProjectOfflineNow(LicenseCacheDocument cache, DateTimeOffset localNow)
    {
        if (cache.LastServerTimeUtc is { } server && cache.LastLocalUtc is { } lastLocal)
        {
            return server + (localNow - lastLocal);
        }

        return localNow;
    }

    /// <summary>
    /// 时钟回拨判定：本地时间低于历史最大值超过容差即视为异常。
    /// 只拦“往回拨”（想延长授权），往前调由“到期日固定 + 服务端锚点”自然兜住。
    /// </summary>
    private static bool IsClockRolledBack(LicenseCacheDocument cache, DateTimeOffset localNow, LicenseSettings settings)
    {
        if (cache.MaxSeenLocalUtc is not { } maxSeen)
        {
            return false;
        }

        TimeSpan tolerance = TimeSpan.FromHours(Math.Clamp(settings.ClockSkewToleranceHours, 0, 72));
        return localNow < maxSeen - tolerance;
    }

    private static DateTimeOffset MaxOf(DateTimeOffset? existing, DateTimeOffset value) =>
        existing is { } current && current > value ? current : value;

    /// <summary>取语言键；带参时做格式化。缺键的告警由 LanguageManager 自己记。</summary>
    private static string L(string key, params object[] args) =>
        args.Length == 0
            ? LanguageManager.Instance[key]
            : string.Format(LanguageManager.Instance[key], args);
}
