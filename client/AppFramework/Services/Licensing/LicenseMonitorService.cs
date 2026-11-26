using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.UI.Notifications;

namespace AppFramework.Services.Licensing;

/// <summary>
/// 授权监控后台服务：按 <see cref="LicenseSettings.CheckIntervalHours"/> 周期复检，并在判定**降级**时刷新右下角常驻卡片。
/// <para>
/// 卡片由 <see cref="ILicenseService.ObserveState"/> 驱动，而不是只认本服务自己发起的那几轮复检：
/// 关于页「立即校验」、授权窗轮询等任何刷新路径检测到吊销/锁定时，都在这里统一出卡片；
/// 否则管理端吊销恰好在那些路径落地时，右下角不会有任何告警。
/// </para>
/// <para>
/// 运行期转为 <see cref="LicenseGuardStatus.Locked"/> 时**不中断进行中的测试**：只把卡片升级为红色常驻，
/// 下一次启动才拦截（避免宽限到期恰好打断在测工单）。
/// </para>
/// <para>
/// <b>提示必须精确</b>：启动顺序是「本地判定 → 建主窗 → 本服务 Start → 网关连接」，若拿这一刻的本地证据直接提示，
/// 就会出现“管理端已续到 365 天、本机还靠临期离线码 → 报即将到期”的误报。因此每日提示只在两种时机决断：
/// ①在线查询成功（权威判定）；②网关确认未启用，或启动 60 秒仍连不上（确实只能按本地证据）。
/// </para>
/// <para>
/// 只实现 <c>Start/Dispose</c> 而不实现 <c>IHostedService</c>：本项目由 WPF 掌管生命周期，
/// 宿主 <c>IHost</c> 从不 Start（既有的 DiskMonitor/HistoryCleanup/SpoolRetry 都是同一口径），
/// 用 <c>IHostedService</c> 反而永远不会被调用。
/// </para>
/// </summary>
public sealed class LicenseMonitorService : IDisposable
{
    private const string Source = "License";
    private const string CardKey = "LICENSE|Status";

    /// <summary>推送去抖窗口：管理端连续操作（批量发放、连续吊销）只折成一次刷新。</summary>
    private static readonly TimeSpan PushDebounce = TimeSpan.FromMilliseconds(200);

    /// <summary>启动期等待网关结论的上限：超过即按本地证据做每日提示，不再无限等（纯离线现场最多晚 1 分钟）。</summary>
    private static readonly TimeSpan GatewayDecisionTimeout = TimeSpan.FromSeconds(60);

    private readonly ILicenseService _license;
    private readonly IConfigManager _configManager;
    private readonly IServerGateway _gateway;
    private readonly TimeProvider _timeProvider;

    /// <summary>推送去抖的换代锁：新的一次变更取消上一轮未到期的等待。</summary>
    private readonly object _pushGate = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IDisposable? _gatewaySubscription;
    private IDisposable? _licenseSubscription;
    private CancellationTokenSource? _pushDebounce;
    private LicenseState _lastState;

    /// <summary>本次运行是否已就「每日提示」做出决断（0=未决断，1=已决断）。</summary>
    private int _dailyDecisionMade;

    private bool _disposed;

    public LicenseMonitorService(
        ILicenseService license,
        IConfigManager configManager,
        IServerGateway gateway,
        TimeProvider? timeProvider = null)
    {
        _license = license ?? throw new ArgumentNullException(nameof(license));
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lastState = license.State;
    }

    /// <summary>启动周期复检、网关状态订阅与授权变更推送订阅。重复调用幂等；启动失败只记日志，不阻断主流程。</summary>
    public void Start()
    {
        if (_disposed || _loop is not null)
        {
            return;
        }

        _lastState = _license.State;
        _cts = new CancellationTokenSource();

        // 判定流是唯一事实来源：订阅即收到当前值（与 _lastState 相同，去重后不会误报）；
        // 之后任何刷新路径（本服务复检、关于页手动校验、授权窗轮询）产生的新判定都从这里出卡片。
        _licenseSubscription = _license.ObserveState().Subscribe(new LicenseStateObserver(NotifyIfChanged));

        // 网关状态：Online 时立刻拿权威判定；Disabled（未启用服务器连接）时本地证据就是最终事实
        _gatewaySubscription = _gateway.ObserveState().Subscribe(new StateObserver(OnGatewayStateChanged));
        _gateway.LicenseChangedReceived += OnLicenseChanged;

        _loop = Task.Run(() => RunAsync(_cts.Token));
        _ = Task.Run(() => RunGatewayDecisionTimeoutAsync(_cts.Token));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            // 启动时先补一轮在线校验：开机判定只用了本地缓存（不拖慢启动，见 EvaluateLocalAsync），
            // 服务端的吊销/续期要靠这一轮尽快落地，而不是等满一个周期。
            await RefreshOnceAsync(cancellationToken).ConfigureAwait(false);

            LicenseSettings settings = _configManager.Get<LicenseSettings>() ?? new LicenseSettings();
            TimeSpan interval = TimeSpan.FromHours(Math.Clamp(settings.CheckIntervalHours, 1, 168));

            using var timer = new PeriodicTimer(interval, _timeProvider);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await RefreshOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 单次复检失败不得打断后台循环（RefreshAsync 内部已兜住绝大多数情况）
                    AppLogger.Error("授权周期复检失败（下个周期重试）：" + ex.Message, ex, Source, category: LogCategory.Security);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 退出中
        }
        catch (Exception ex)
        {
            AppLogger.Error("授权监控循环异常退出：" + ex.Message, ex, Source, category: LogCategory.Security);
        }
    }

    /// <summary>
    /// 启动期决断兜底：等 <see cref="GatewayDecisionTimeout"/> 仍未拿到在线结论，就用本地证据做每日提示。
    /// 局域网连不上服务端是常态（客户现场可能根本没配服务器），不能为等结论而把提示一直压着。
    /// </summary>
    private async Task RunGatewayDecisionTimeoutAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(GatewayDecisionTimeout, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_gateway.State != ServerConnectionState.Online)
        {
            await MaybeNotifyDailyAsync(_license.State).ConfigureAwait(false);
        }
    }

    /// <summary>复检一轮；卡片刷新由判定流订阅统一完成。取消异常上抛（按退出处理），其余异常只记日志不打断循环。</summary>
    private async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _license.RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("授权复检失败（等下一轮）：" + ex.Message, ex, Source, category: LogCategory.Security);
        }
    }

    /// <summary>
    /// 网关连接状态变化：<c>Online</c> 立刻复检拿权威判定（顺带做每日提示决断）；
    /// <c>Disabled</c>（未启用服务器连接）说明本机永远不会拿到在线事实，就地用本地证据决断。
    /// <c>Connecting</c>/<c>Offline</c> 一律挂起——等它连上，或由启动期 60 秒兜底接手。
    /// </summary>
    private void OnGatewayStateChanged(ServerConnectionState state)
    {
        switch (state)
        {
            case ServerConnectionState.Online:
                _ = RefreshForGatewayAsync();
                break;

            case ServerConnectionState.Disabled:
                _ = MaybeNotifyDailyAsync(_license.State);
                break;
        }
    }

    /// <summary>网关上线后的权威复检：卡片由判定流刷新，并用这次判定做每日提示决断。</summary>
    private async Task RefreshForGatewayAsync()
    {
        CancellationToken token = _cts?.Token ?? CancellationToken.None;
        try
        {
            LicenseState state = await _license.RefreshAsync(token).ConfigureAwait(false);
            await MaybeNotifyDailyAsync(state).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 退出中
        }
        catch (Exception ex)
        {
            AppLogger.Error("网关上线后授权复检失败：" + ex.Message, ex, Source, category: LogCategory.Security);
        }
    }

    /// <summary>
    /// 收到服务端授权变更推送：200ms 去抖后重拉一次权威判定（**不采信载荷里的日期/编号**），
    /// 卡片由判定流刷新，本路径只补一条全局提示。推送丢失/离线期间的变更由 Online 触发的权威复检兜住。
    /// </summary>
    private void OnLicenseChanged(LicenseChangedCommand command)
    {
        CancellationToken token;
        lock (_pushGate)
        {
            _pushDebounce?.Cancel();
            _pushDebounce?.Dispose();
            _pushDebounce = CancellationTokenSource.CreateLinkedTokenSource(_cts?.Token ?? CancellationToken.None);
            token = _pushDebounce.Token;
        }

        _ = RefreshAfterPushAsync(token);
    }

    private async Task RefreshAfterPushAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(PushDebounce, _timeProvider, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 更近的一次变更取代了本轮
            return;
        }

        try
        {
            LicenseState state = await _license.RefreshAsync(token).ConfigureAwait(false);
            NotifyPushResult(state);
        }
        catch (OperationCanceledException)
        {
            // 退出中
        }
        catch (Exception ex)
        {
            AppLogger.Error("授权变更推送后复检失败：" + ex.Message, ex, Source, category: LogCategory.Security);
        }
    }

    /// <summary>推送触发的全局提示：可用时带到期日与剩余天数；不可用时只说“已变更，详情见卡片”。</summary>
    private void NotifyPushResult(LicenseState state)
    {
        bool usable = state.Status != LicenseGuardStatus.Locked;
        string text = usable
            ? string.Format(
                LanguageManager.Instance["LIC_Msg_PushUpdated"],
                state.NotAfter?.ToLocalTime().ToString("yyyy-MM-dd") ?? "—",
                state.RemainingDays)
            : LanguageManager.Instance["LIC_Msg_PushEnded"];

        PostToUi(() =>
        {
            if (usable)
            {
                NotificationManager.Success(text);
            }
            else
            {
                NotificationManager.Warning(text);
            }
        });
    }

    /// <summary>
    /// 每日提示：一次运行只决断一次（跨重启的“一天一次”由 <see cref="ILicenseService.TryMarkDailyNoticeAsync"/> 负责）。
    /// 正文统一带来源与「授权设置位置」，让现场一眼知道该去哪儿改。
    /// </summary>
    private async Task MaybeNotifyDailyAsync(LicenseState state)
    {
        bool needsNotice = state.Status is LicenseGuardStatus.ExpiringSoon
            or LicenseGuardStatus.GracePeriod
            or LicenseGuardStatus.Locked;

        if (Interlocked.Exchange(ref _dailyDecisionMade, 1) != 0 || !needsNotice)
        {
            return;
        }

        try
        {
            if (!await _license.TryMarkDailyNoticeAsync().ConfigureAwait(false))
            {
                return;
            }

            string message = ComposeMessage(state);
            bool warning = state.Status == LicenseGuardStatus.ExpiringSoon;
            PostToUi(() =>
            {
                if (warning)
                {
                    NotificationManager.Warning(message);
                }
                else
                {
                    NotificationManager.Error(message);
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("授权每日提示失败：" + ex.Message, ex, Source, category: LogCategory.Security);
        }
    }

    /// <summary>
    /// 状态变化时刷新右下角常驻卡片；恢复为正常/不限制时撤掉卡片。
    /// 由 <see cref="ILicenseService.ObserveState"/> 订阅驱动，回调线程即刷新完成线程（授权服务内部串行），
    /// 卡片/清除操作内部会编组回 UI 线程。
    /// </summary>
    private void NotifyIfChanged(LicenseState state)
    {
        LicenseState previous = _lastState;
        _lastState = state;

        if (state.Status is LicenseGuardStatus.Active or LicenseGuardStatus.Unmanaged)
        {
            // 正常可用、或服务端未启用授权管理：都不该有常驻卡片（后者为升级平滑态）
            AlarmCenter.Instance.Clear(CardKey);
            return;
        }

        if (previous.Status == state.Status
            && previous.Origin == state.Origin
            && string.Equals(previous.Message, state.Message, StringComparison.Ordinal))
        {
            return;
        }

        string title = LanguageManager.Instance["LIC_Card_Title"];
        string message = ComposeMessage(state);

        // 即将到期用警告色，宽限/锁定用危险色并要求人工确认（运行期锁定只提示不打断，下次启动才拦截）
        if (state.Status == LicenseGuardStatus.ExpiringSoon)
        {
            NotificationManager.RaiseCard(CardKey, AppMessageLevel.Warning, title, message, ack: false, sticky: true);
            return;
        }

        NotificationManager.RaiseCard(CardKey, AppMessageLevel.Error, title, message, ack: true, sticky: true);
    }

    /// <summary>提示正文统一格式：判定文案（来源）+ 授权设置位置，避免“只说快到期却不说在哪儿改”。</summary>
    private static string ComposeMessage(LicenseState state) =>
        $"{state.Message}（{OriginTextOf(state.Origin)}）{Environment.NewLine}{LanguageManager.Instance["LIC_Msg_SettingsLocation"]}";

    private static string OriginTextOf(LicenseOrigin origin) => origin switch
    {
        LicenseOrigin.Online => LanguageManager.Instance["LIC_Origin_Online"],
        LicenseOrigin.OfflineCode => LanguageManager.Instance["LIC_Origin_Offline"],
        _ => LanguageManager.Instance["LIC_Origin_None"],
    };

    /// <summary>提示宿主都在 UI 线程上，后台回调统一编组过去。</summary>
    private static void PostToUi(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _gateway.LicenseChangedReceived -= OnLicenseChanged;
            _gatewaySubscription?.Dispose();
            _gatewaySubscription = null;
            _licenseSubscription?.Dispose();
            _licenseSubscription = null;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("授权监控解绑网关订阅失败：" + ex.Message, Source, category: LogCategory.Security);
        }

        lock (_pushGate)
        {
            _pushDebounce?.Cancel();
            _pushDebounce?.Dispose();
            _pushDebounce = null;
        }

        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // 关停路径上的异常不上抛
        }

        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    /// <summary>
    /// BCL 观察器薄适配：把 <see cref="IObservable{T}"/> 接到委托上（不用 System.Reactive 的
    /// Subscribe(Action) 扩展，它与 ReactiveUI 的同名扩展在本工程编译图里有歧义）。
    /// </summary>
    private sealed class LicenseStateObserver : IObserver<LicenseState>
    {
        private readonly Action<LicenseState> _onNext;

        public LicenseStateObserver(Action<LicenseState> onNext) => _onNext = onNext;

        public void OnNext(LicenseState value) => _onNext(value);

        public void OnError(Exception error) =>
            AppLogger.Warn("授权判定流订阅异常：" + error.Message, Source, category: LogCategory.Security);

        public void OnCompleted()
        {
            // 判定流随进程生命周期存在，不期望完流
        }
    }

    /// <summary>
    /// BCL 观察器薄适配：把 <see cref="IObservable{T}"/> 接到委托上（不用 System.Reactive 的
    /// Subscribe(Action) 扩展，它与 ReactiveUI 的同名扩展在本工程编译图里有歧义）。
    /// </summary>
    private sealed class StateObserver : IObserver<ServerConnectionState>
    {
        private readonly Action<ServerConnectionState> _onNext;

        public StateObserver(Action<ServerConnectionState> onNext) => _onNext = onNext;

        public void OnNext(ServerConnectionState value) => _onNext(value);

        public void OnError(Exception error) =>
            AppLogger.Warn("授权监控网关状态订阅异常：" + error.Message, Source, category: LogCategory.Security);

        public void OnCompleted()
        {
            // 连接状态流随进程生命周期存在，不期望完流
        }
    }
}
