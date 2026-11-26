using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Platform.Client;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;
using Microsoft.AspNetCore.SignalR.Client;
using Platform.Contracts.Apps;
using Platform.Contracts.Devices;
using Platform.Contracts.Identity;
using Platform.Contracts.Permissions;

namespace AppFramework.Communication.Server;

/// <summary>
/// <see cref="IServerGateway"/> 的 HTTP + SignalR 实现（ST-11）。
/// <para>
/// 鉴权模型：网关用连接设置里的应用 AppKey/ApiKey 向平台换 M2M 服务令牌
/// （<c>POST /api/v1/apps/token</c>，经 <see cref="PlatformClient.RequestServiceTokenAsync"/>），
/// 再以 <c>access_token</c> 连平台设备 Hub（<see cref="DeviceHubPaths.Root"/>，<c>[Authorize]</c>）。
/// M2M 没有刷新令牌：令牌将到期时按同样的 Key 再换一次。该登录独立于用户对本地/服务端账号的交互登录。
/// </para>
/// 连接由单一“监督循环”驱动：换令牌 → 连 Hub → RegisterInstallation → 周期 Heartbeat；任一环失败按指数退避重连
/// （初始取配置 <c>ReconnectSeconds</c>，上限 5 分钟）。状态经 <see cref="BehaviorSubject{T}"/> 广播（含初始值）。
/// </summary>
public sealed class ServerGateway : IServerGateway, IDisposable
{
    private const string Source = "ServerGateway";
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    /// <summary>
    /// M2M 令牌申请的权限集（平台权限码）：只覆盖设备实际用到的客户端端点
    /// （检查更新、文档、备份、授权只读）。API Key 未授予其中任一项时换令牌会被明确拒绝，
    /// 比拿全部权限的令牌更早暴露签发配置错误。
    /// </summary>
    internal static readonly string[] DeviceScopes =
    [
        PermissionCatalog.VersionsReleaseRead,
        PermissionCatalog.VersionsArtifactDownload,
        PermissionCatalog.DocumentRead,
        PermissionCatalog.BackupRead,
        PermissionCatalog.BackupCreate,
        PermissionCatalog.LicenseRead,
    ];

    private readonly DeviceIdentityProvider _identity;
    private readonly ConnectionStateSource _state;
    private readonly Func<ServerClientOptions, PlatformClient> _platformFactory;
    private readonly Lock _gate = new();

    private readonly CancellationTokenSource _appStop = new();
    private CancellationTokenSource? _linkedCts;
    private Task? _supervisorTask;
    private volatile HubConnection? _hub;

    // ST-13：注册成功后平台分配的安装实例/物理节点 Guid（备份按安装实例归属本机）；断开置空。
    private Guid? _serverInstallationId;
    private Guid? _serverNodeId;

    // ST-13：待机上报状态镜像——高层（BackupCoordinator）写入，心跳携带，避免与 ReportStationState 互相覆盖。
    // 默认 Online（安全侧：未接入状态源前宁可被判非待机）；枚举平铺读写，心跳每轮取当前快照。
    private DeviceOnlineStatus _stationStatus = DeviceOnlineStatus.Online;

    // ST-12：设备级 JWT 缓存。监督循环每轮登录成功后写入；UpdateClient 走 HTTP 时优先复用，
    // 快过期（留 1 分钟余量）则按需重新登录一次（与监督循环互不干扰，登录本身幂等）。
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private volatile string? _accessToken;
    private DateTimeOffset _tokenExpiresAt;

    // M2.1：应用权限清单。锁状态以每次 M2M 令牌响应的 permissionsLocked 为准；
    // 未锁时每进程最多上报一次（_manifestAttempted=1），临时失败（5xx/超时）归零以便下轮令牌/重连重试。
    private readonly ClientPermissionManifestClient? _manifestClient;
    private volatile bool _permissionsLocked;
    private int _manifestAttempted;
    private volatile PermissionManifestStatus _manifestStatus = PermissionManifestStatus.Unknown;
    private int _manifestErrorCode;

    // ST-13：下发/重启事件向高层转发的载体（每次建连时重新挂到 hub.On；断开后自然失效）。
    /// <inheritdoc/>
    public event Action<ConfigPushCommand>? PushConfigReceived;

    /// <inheritdoc/>
    public event Action<RestartCommand>? RestartReceived;

    /// <inheritdoc/>
    /// <remarks>
    /// 平台设备 Hub 定向推送授权变更（签发/续期/吊销）到本机该应用的活跃安装实例；
    /// 推送只是提示，授权监控服务收到后去抖复检 /status 并验签，断线丢失由重连上线复检兜底。
    /// </remarks>
    public event Action<LicenseChangedCommand>? LicenseChangedReceived;

    // 平台推送停用（G2）后的进程内标记：监督循环据此进入长退避，注册成功即清除。
    private static readonly TimeSpan DisabledReconnectDelay = TimeSpan.FromMinutes(5);

    private volatile bool _serverDisabled;

    /// <inheritdoc/>
    /// <remarks>
    /// 收到即置 <c>_serverDisabled</c> 并停连接：监督循环转 ≥5min 长退避（不盲目抢连），
    /// 管理端重新启用后由长退避轮询自然恢复；Reason 透出给 UI 明示。
    /// </remarks>
    public event Action<InstallationDisabledCommand>? InstallationDisabledReceived;

    /// <inheritdoc/>
    public event Action<NodeDisabledCommand>? NodeDisabledReceived;

    /// <inheritdoc/>
    public event Action<UserSessionRevokedCommand>? UserSessionRevokedReceived;

    /// <inheritdoc/>
    public event Action<ReleasePublishedCommand>? ReleasePublishedReceived;

    /// <inheritdoc/>
    public event Action<DocumentChangedCommand>? DocumentChangedReceived;

    /// <inheritdoc/>
    public event Action<PermissionManifestChangedCommand>? PermissionManifestChangedReceived;

    public ServerGateway(DeviceIdentityProvider identity)
        : this(identity, CreatePlatformClient, manifestClient: null)
    {
    }

    /// <summary>组合根接缝：注入权限清单上报客户端（共享 <see cref="HttpClient"/>）。</summary>
    internal ServerGateway(DeviceIdentityProvider identity, ClientPermissionManifestClient manifestClient)
        : this(identity, CreatePlatformClient, manifestClient)
    {
    }

    /// <summary>
    /// 测试接缝：注入平台 SDK 工厂，令牌获取可指向本地桩服务而不发真实请求。
    /// 不传 <paramref name="manifestClient"/> 时不上报权限清单（与 M2.1 之前行为一致）。
    /// </summary>
    internal ServerGateway(
        DeviceIdentityProvider identity,
        Func<ServerClientOptions, PlatformClient> platformFactory,
        ClientPermissionManifestClient? manifestClient = null)
    {
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _platformFactory = platformFactory ?? throw new ArgumentNullException(nameof(platformFactory));
        _manifestClient = manifestClient;

        ServerConnectionSettings initial = LoadSettings();
        _state = new ConnectionStateSource(initial.Enabled && HasCredentials(initial) ? ServerConnectionState.Offline : ServerConnectionState.Disabled);

        // 设置页保存后热生效：Enabled 关闭即断连置灰，开启即后台拉起连接（沿用 ConfigChanged 事件模式）。
        ConfigManager.Instance.ConfigChanged += OnConfigChanged;
    }

    /// <inheritdoc/>
    public ServerConnectionState State => _state.Current;

    /// <inheritdoc/>
    public IObservable<ServerConnectionState> ObserveState() => _state;

    /// <inheritdoc/>
    public bool IsOnline => State == ServerConnectionState.Online;

    /// <inheritdoc/>
    public DeviceOnlineStatus StationStatus
    {
        get => _stationStatus;
        set => _stationStatus = value;
    }

    /// <inheritdoc/>
    public Guid? ServerInstallationId => _serverInstallationId;

    /// <inheritdoc/>
    public Guid? ServerNodeId => _serverNodeId;

    /// <inheritdoc/>
    public PermissionManifestStatus PermissionManifestStatus => _manifestStatus;

    /// <inheritdoc/>
    public int? PermissionManifestErrorCode => _manifestErrorCode == 0 ? null : _manifestErrorCode;

    /// <inheritdoc/>
    public string DeviceName => _identity.DisplayName;

    /// <inheritdoc/>
    public Uri? RestBaseUri
    {
        get
        {
            ServerClientOptions opt = LoadOptions();
            return opt.Enabled ? opt.BaseUri : null;
        }
    }

    /// <inheritdoc/>
    public bool IsSingleLoginAvailable => RestBaseUri is not null;

    /// <inheritdoc/>
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        // 快过期判定留 1 分钟余量：下载/校验是多次请求的长流程，中途过期会比不上签名头更难排查
        DateTimeOffset refreshBefore = DateTimeOffset.UtcNow.AddMinutes(1);
        if (_accessToken is { Length: > 0 } token && _tokenExpiresAt > refreshBefore)
        {
            return token;
        }

        await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 排队期间监督循环可能刚刷新过，再检一次
            token = _accessToken;
            if (token is { Length: > 0 } && _tokenExpiresAt > refreshBefore)
            {
                return token;
            }

            ServerClientOptions opt = LoadOptions();
            if (!opt.Enabled || opt.BaseUri is null || !opt.HasCredentials)
            {
                return null;
            }

            return await LoginAndCacheAsync(opt, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        // 语义为「发起连接」：启动监督循环即返回，连接与重连状态经 ObserveState 透出。
        // 不可 await 监督任务——它在整个在线期间都不结束，会把调用方（保存按钮/启动续体）永久挂起。
        ConnectCore(cancellationToken);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task ReconnectAsync(CancellationToken cancellationToken = default)
    {
        await DisconnectAsync(cancellationToken).ConfigureAwait(false);

        Task? previous;
        lock (_gate)
        {
            previous = _supervisorTask;
        }

        if (previous is not null)
        {
            try
            {
                await previous.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                AppLogger.Warn("旧服务器网关监督循环未在 10 秒内退出，重连将由现有循环接管。", Source, category: LogCategory.External);
            }
        }

        ConnectCore(cancellationToken);
    }

    /// <summary>按当前配置确保监督循环在跑（已在跑则不动）。</summary>
    private void ConnectCore(CancellationToken cancellationToken)
    {
        if (!LoadOptions().Enabled)
        {
            SetState(ServerConnectionState.Disabled);
            return;
        }

        EnsureStarted(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        StopSupervisor();
        HubConnection? hub = _hub;
        if (hub is not null)
        {
            try
            {
                await hub.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // 断开尽力而为
            }
        }
    }

    /// <inheritdoc/>
    public async Task<SingleLoginSessionInfo?> RedeemSingleLoginKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        ServerClientOptions opt = LoadOptions();
        if (!opt.Enabled || opt.BaseUri is null)
        {
            return null;
        }

        try
        {
            // 兑换是匿名入口，不需要 AppKey/ApiKey；临时令牌只留在这一次性客户端实例里，
            // 不写 _accessToken，后台 M2M 令牌与监督循环不受影响。
            using PlatformClient platform = _platformFactory(opt);
            TemporarySessionResponse session = await platform
                .RedeemSingleKeyAsync(
                    key,
                    _identity.Fingerprint,
                    _identity.MachineCode,
                    _identity.InstallGuid,
                    cancellationToken)
                .ConfigureAwait(false);
            return MapSession(session);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DeviceIdentityUnavailableException)
        {
            // 主标识缺失是用户可修复的环境问题，不能吞成“密钥无效/账号未命中”。
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"单次密钥兑换失败：{ex.Message}", ex, Source, category: LogCategory.Security);
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<SingleLoginSessionInfo?> SignInWithPasswordAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
        {
            return null;
        }

        ServerClientOptions opt = LoadOptions();
        if (!opt.Enabled || opt.BaseUri is null || opt.AppKey.Length == 0)
        {
            return null;
        }

        try
        {
            // 口令登录与 M2M 分开：一次性客户端实例只取主体自述，不写 _accessToken。
            using PlatformClient platform = _platformFactory(opt);
            LoginResponse session = await platform
                .SignInAsync(
                    userName,
                    password,
                    opt.AppKey,
                    _identity.Fingerprint,
                    _identity.MachineCode,
                    _identity.InstallGuid,
                    cancellationToken)
                .ConfigureAwait(false);
            return MapSession(session.User, session.ExpiresAt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DeviceIdentityUnavailableException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 口令错误/账号禁用/服务端不可达都按“服务器未命中”处理，由本地登录返回原有提示。
            AppLogger.Warn($"服务器账号登录失败：{ex.Message}", Source, category: LogCategory.Security);
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<string?> BeginQrLoginAsync(CancellationToken cancellationToken = default)
    {
        ServerClientOptions opt = LoadOptions();
        if (!opt.Enabled || opt.BaseUri is null)
        {
            return null;
        }

        try
        {
            using PlatformClient platform = _platformFactory(opt);
            QrSessionCreatedDto created = await platform
                .CreateQrLoginSessionAsync(
                    _identity.Fingerprint,
                    _identity.DisplayName,
                    opt.AppKey,
                    _identity.MachineCode,
                    _identity.InstallGuid,
                    cancellationToken)
                .ConfigureAwait(false);
            return created.Payload;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DeviceIdentityUnavailableException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"扫码登录会话创建失败：{ex.Message}", Source, category: LogCategory.Security);
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<SingleLoginSessionInfo?> WaitForQrLoginAsync(string payload, int timeoutSeconds, CancellationToken cancellationToken = default)
    {
        if (!TryParseQrRequestId(payload, out Guid requestId))
        {
            return null;
        }

        ServerClientOptions opt = LoadOptions();
        if (!opt.Enabled || opt.BaseUri is null)
        {
            return null;
        }

        try
        {
            using PlatformClient platform = _platformFactory(opt);
            TemporarySessionResponse session = await platform
                .WaitForQrLoginApprovalAsync(requestId, TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)), cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return MapSession(session);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 拒绝/过期/超时都走这里：扫码解锁只需要“是否通过”，失败原因不影响主流程。
            AppLogger.Warn($"扫码登录等待未通过：{ex.Message}", Source, category: LogCategory.Security);
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task CancelQrLoginAsync(string payload, CancellationToken cancellationToken = default)
    {
        if (!TryParseQrRequestId(payload, out Guid requestId))
        {
            return;
        }

        ServerClientOptions opt = LoadOptions();
        if (!opt.Enabled || opt.BaseUri is null)
        {
            return;
        }

        try
        {
            using PlatformClient platform = _platformFactory(opt);
            await platform.CancelQrLoginSessionAsync(requestId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 停码清理是尽力而为：失败最多留一张待审批单（服务端 10 分钟后自然过期），不影响主流程。
            AppLogger.Warn($"扫码会话取消失败：{ex.Message}", Source, category: LogCategory.Security);
        }
    }

    /// <summary>
    /// 从二维码载荷（管理台审批页链接）末段取请求 id；也接受裸 Guid。
    /// 不限定 scheme：服务端纯 http 部署时载荷是 <c>http://…</c>，与 https 同一路径解析。
    /// </summary>
    private static bool TryParseQrRequestId(string? payload, out Guid requestId)
    {
        requestId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(payload))
        {
            return false;
        }

        string s = payload.Trim();
        int cut = s.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            s = s[..cut];
        }

        int slash = s.LastIndexOf('/');
        if (slash >= 0)
        {
            s = s[(slash + 1)..];
        }

        return Guid.TryParse(s, out requestId);
    }

    private static SingleLoginSessionInfo MapSession(TemporarySessionResponse session) =>
        MapSession(session.User, session.ExpiresAt);

    private static SingleLoginSessionInfo MapSession(UserSessionDto user, DateTimeOffset expiresAt) =>
        new(
            user.UserId,
            user.UserName,
            user.DisplayName,
            user.Roles,
            user.Permissions,
            expiresAt);

    /// <inheritdoc/>
    public async Task ReportStationStateAsync(DeviceOnlineStatus status, CancellationToken cancellationToken = default)
    {
        HubConnection? hub = _hub;
        if (hub is null || hub.State != HubConnectionState.Connected)
        {
            return;
        }

        try
        {
            await hub.InvokeAsync(DeviceHubMethods.ReportStationState, PlatformDeviceContractAdapter.ToStationState(status), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"上报工位状态失败（{status}）：{ex.Message}", Source, category: LogCategory.External);
        }
    }

    /// <inheritdoc/>
    public async Task ReportConfigPushAckAsync(ConfigPushAck ack, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ack);
        HubConnection? hub = _hub;
        if (hub is null || hub.State != HubConnectionState.Connected)
        {
            AppLogger.Warn($"下发回执无法发送（未连接）：BackupId={ack.BackupId}，Success={ack.Success}", Source, category: LogCategory.External);
            return;
        }

        try
        {
            await hub.InvokeAsync(DeviceHubMethods.AcknowledgeConfigPush, PlatformDeviceContractAdapter.ToAck(ack), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 断链时 ack 丢失属预期：服务端按 60s 超时标记失败（ST-13 自测点）
            AppLogger.Error($"下发回执发送失败：BackupId={ack.BackupId}，{ex.Message}", ex, Source, category: LogCategory.External);
        }
    }

    private void EnsureStarted(CancellationToken callerToken)
    {
        lock (_gate)
        {
            if (_supervisorTask is { IsCompleted: false })
            {
                return;
            }

            _linkedCts?.Dispose();
            _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _appStop.Token);
            CancellationToken token = _linkedCts.Token;
            _supervisorTask = Task.Run(() => RunSupervisorAsync(token), CancellationToken.None);
        }
    }

    private void StopSupervisor()
    {
        SetState(ServerConnectionState.Disabled);
        lock (_gate)
        {
            _linkedCts?.Cancel();
        }
    }

    /// <summary>
    /// 监督循环：每轮重读配置。启用但凭据被清空时置 <c>Disabled</c> 并**绝不发起登录**
    /// （默认已不内置任何凭据，此守卫兜底未配置/手动清空的场景），仅一次性告警提示配置，等设置页保存后 ConfigChanged 热启动。
    /// </summary>
    private async Task RunSupervisorAsync(CancellationToken token)
    {
        int attempt = 0;
        bool credentialsWarned = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                ServerClientOptions opt = LoadOptions();

                if (!opt.Enabled)
                {
                    SetState(ServerConnectionState.Disabled);
                    // 关闭开关时不空转：短暂休眠等待 ConfigChanged 重启动或本任务被取消退出
                    await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                    continue;
                }

                if (!opt.HasCredentials)
                {
                    SetState(ServerConnectionState.Disabled);
                    if (!credentialsWarned)
                    {
                        credentialsWarned = true;
                        AppLogger.Warn("服务器连接已启用但未配置应用 AppKey/ApiKey，网关保持禁用；请在设置-连接设置的服务器连接分区录入管理台签发的应用凭据。", Source, category: LogCategory.Config);
                    }
                    await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                    continue;
                }
                credentialsWarned = false;

                if (!opt.HasEndpoint || opt.HubUri is null)
                {
                    SetState(ServerConnectionState.Offline);
                    AppLogger.Warn("服务器端点无效（基地址/HubUrl 无法解析），等待配置修正。", Source, category: LogCategory.Config);
                    await Task.Delay(opt.ReconnectBaseDelay, token).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    SetState(ServerConnectionState.Connecting);
                    string accessToken = await LoginAndCacheAsync(opt, token).ConfigureAwait(false);
                    await ConnectAndMaintainAsync(opt, accessToken, token).ConfigureAwait(false);
                    attempt = 0;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    attempt++;
                    AppLogger.Error($"服务器连接失败（第 {attempt} 次）：{ex.Message}", ex, Source, category: LogCategory.External);
                }

                if (token.IsCancellationRequested)
                {
                    break;
                }

                // 停用标记优先：置 Disabled + 固定长退避（≥5min），不走激进重连；管理端重新启用后由本路径自然恢复。
                if (_serverDisabled)
                {
                    SetState(ServerConnectionState.Disabled);
                    AppLogger.Info($"已被服务端停用，将在 {DisabledReconnectDelay.TotalMinutes:F0} 分钟后重试。", Source, category: LogCategory.External);
                    await Task.Delay(DisabledReconnectDelay, token).ConfigureAwait(false);
                    continue;
                }

                SetState(ServerConnectionState.Offline);
                TimeSpan backoff = ComputeBackoff(opt.ReconnectBaseDelay, attempt);
                AppLogger.Info($"将在 {backoff.TotalSeconds:F0}s 后重试服务器连接。", Source, category: LogCategory.External);
                await Task.Delay(backoff, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止（禁用/退出）
        }
        finally
        {
            lock (_gate)
            {
                _supervisorTask = null;
            }
        }
    }

    private async Task ConnectAndMaintainAsync(ServerClientOptions opt, string accessToken, CancellationToken token)
    {
        HubConnection hub = new HubConnectionBuilder()
            .WithUrl(opt.HubUri!.ToString(), o => o.AccessTokenProvider = () => Task.FromResult<string?>(accessToken))
            .Build();

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        // ST-13：服务端->客户端的下发/重启事件订阅（逐连接注册，随本 hub 实例销毁而失效）。
        // 处理器只做“转发给高层”，不在 SignalR 线程上做重活/回 UI；回调用 null 条件避免未连接时 NRE。
        // 平台事件载荷是本域记录（种类为字符串词表），经适配层还原成旧门面 DTO，业务层无需感知平台契约。
        hub.On<DeviceConfigPush>(DeviceHubEvents.ConfigPush,
            push => PushConfigReceived?.Invoke(PlatformDeviceContractAdapter.ToPushCommand(push)));
        hub.On<DeviceRestart>(DeviceHubEvents.Restart,
            restart => RestartReceived?.Invoke(PlatformDeviceContractAdapter.ToRestartCommand(restart)));
        // 授权变更：平台经设备 Hub 定向推送到本机该应用的活跃安装实例（签发/续期/吊销）。
        // 推送只是提示：LicenseMonitorService 收到后去抖复检 /status 并验签，断线丢失由重连上线复检兜底。
        hub.On<LicenseChangedNotification>(DeviceHubEvents.LicenseChanged,
            notice => LicenseChangedReceived?.Invoke(PlatformDeviceContractAdapter.ToLicenseChanged(notice)));
        // G2 停用：服务端落库后先发事件再于下次上行强制断线。这里记原因、置长退避标记并主动停连接，
        // 由监督循环接管（Disabled + ≥5min）；恢复靠管理端重新启用后的长退避轮询。
        hub.On<InstallationDisabledNotification>(DeviceHubEvents.InstallationDisabled, notice =>
        {
            AppLogger.Warn(
                $"安装实例已被服务端停用（原因：{notice.Reason ?? "未说明"}），网关进入 {DisabledReconnectDelay.TotalMinutes:F0} 分钟长退避。",
                Source,
                category: LogCategory.External);
            _serverDisabled = true;
            InstallationDisabledReceived?.Invoke(PlatformDeviceContractAdapter.ToInstallationDisabled(notice));
            _ = hub.StopAsync(CancellationToken.None);
        });
        // 节点停用是硬件级：同机全部应用的连接同样被服务端断线，处理与安装实例停用一致。
        hub.On<NodeDisabledNotification>(DeviceHubEvents.NodeDisabled, notice =>
        {
            AppLogger.Warn(
                $"物理节点已被服务端停用（原因：{notice.Reason ?? "未说明"}），网关进入 {DisabledReconnectDelay.TotalMinutes:F0} 分钟长退避。",
                Source,
                category: LogCategory.External);
            _serverDisabled = true;
            NodeDisabledReceived?.Invoke(PlatformDeviceContractAdapter.ToNodeDisabled(notice));
            _ = hub.StopAsync(CancellationToken.None);
        });
        // G3 会话吊销：推送只是提示，本层不断连接；归属比对与登出由登录服务完成，
        // 不配合的残余访问令牌由服务端 epoch 守卫 ≤30s 全路径 401 兜底。
        hub.On<UserSessionRevokedNotification>(DeviceHubEvents.UserSessionRevoked,
            notice => UserSessionRevokedReceived?.Invoke(PlatformDeviceContractAdapter.ToUserSessionRevoked(notice)));
        // W3 广播三件套：应用组广播只是提示，载荷不作事实。版本/文档由消费方抖动回拉（见各服务），
        // 权限清单的回拉在本层内部完成（强制令牌交换复核锁定态并触发重报）。
        hub.On<ReleasePublishedNotification>(DeviceHubEvents.ReleasePublished,
            notice => ReleasePublishedReceived?.Invoke(PlatformDeviceContractAdapter.ToReleasePublished(notice)));
        hub.On<DocumentChangedNotification>(DeviceHubEvents.DocumentChanged,
            notice => DocumentChangedReceived?.Invoke(PlatformDeviceContractAdapter.ToDocumentChanged(notice)));
        hub.On<PermissionManifestChangedNotification>(DeviceHubEvents.PermissionManifestChanged, notice =>
        {
            PermissionManifestChangedReceived?.Invoke(PlatformDeviceContractAdapter.ToPermissionManifestChanged(notice));
            _ = RefreshManifestAfterPushAsync();
        });

        // B9：同设备新会话顶替本连接时，服务端只发事件不强杀——这里收到后主动停止本连接，
        // closed.Task 完成使心跳循环退出，交回监督循环按退避重连（重连会重新注册夺回规范位）。
        hub.On<InstallationSessionReplaced>(DeviceHubEvents.SessionReplaced, replaced =>
        {
            AppLogger.Warn($"连接被同安装实例新会话顶替：{replaced.Reason}", Source, category: LogCategory.External);
            _ = hub.StopAsync(CancellationToken.None);
        });

        _hub = hub;
        try
        {
            await hub.StartAsync(token).ConfigureAwait(false);

            // 注册携带当前分支（问题 3 根因）：服务端设备表 Branch 此前只在管理端编辑时写入，
            // 注册路径写死空串，导致 default 分支备份与设备比对时永远“分支不符”。
            // 取分支与 BackupClient/UpdateClient 同一习惯：本地配置为准，读失败回落 default。
            // 自动名用机器名；自定义名来自连接设置，管理端改过名后服务端不再用客户端值覆盖。
            DeviceRegistrationRequest register = PlatformDeviceContractAdapter.ToRegistration(
                _identity.Identity, _identity.AutoName, _identity.LocalIpAddress, CurrentBranch,
                (int)opt.Heartbeat.TotalSeconds, _identity.CustomName);
            DeviceRegistrationResponse resp = await hub
                .InvokeAsync<DeviceRegistrationResponse>(DeviceHubMethods.RegisterInstallation, register, token)
                .ConfigureAwait(false);
            _serverInstallationId = resp.InstallationId;
            _serverNodeId = resp.NodeId;
            // 注册成功即证明未被停用：清除长退避标记，恢复正常重连节奏。
            _serverDisabled = false;
            AppLogger.Info(
                $"安装实例注册成功：NodeShortId={resp.NodeShortId}，InstallationShortId={resp.InstallationShortId}，"
                + $"InstallationId={resp.InstallationId}，NodeId={resp.NodeId}",
                Source,
                category: LogCategory.External);

            SetState(ServerConnectionState.Online);

            while (!token.IsCancellationRequested && hub.State == HubConnectionState.Connected)
            {
                DeviceHeartbeatRequest heartbeat = PlatformDeviceContractAdapter.ToHeartbeat(_stationStatus, DateTimeOffset.UtcNow);
                await hub.InvokeAsync(DeviceHubMethods.Heartbeat, heartbeat, token).ConfigureAwait(false);

                // 心跳间隔内若连接关闭则尽早退出，交回监督循环重连
                await Task.WhenAny(Task.Delay(opt.Heartbeat, token), closed.Task).ConfigureAwait(false);
            }
        }
        finally
        {
            _hub = null;
            _serverInstallationId = null;
            _serverNodeId = null;
            try
            {
                await hub.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // 忽略断开异常
            }

            await hub.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>本机当前版本分支名（ST-12）：注册帧携带，让服务端设备表 Branch 与实际分支对齐。</summary>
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

    /// <summary>
    /// 用应用 AppKey/ApiKey 换 M2M 服务令牌并写入缓存（ST-12 暴露给 <see cref="GetAccessTokenAsync"/> 复用）。
    /// M2M 无刷新令牌，到期即按同一凭据再换。
    /// 失败抛异常（监督循环按退避重连；HTTP 侧调用方捕获后返回 null）。
    /// </summary>
    private async Task<string> LoginAndCacheAsync(ServerClientOptions opt, CancellationToken token)
    {
        if (opt.BaseUri is null)
        {
            throw new InvalidOperationException("服务器基地址未配置。");
        }

        if (!opt.HasCredentials)
        {
            throw new InvalidOperationException("应用 AppKey/ApiKey 未配置（连接设置-服务器连接）。");
        }

        using PlatformClient platform = _platformFactory(opt);
        M2MTokenResponse issued = await platform.RequestServiceTokenAsync(opt.AppKey, opt.ApiKey, DeviceScopes, token).ConfigureAwait(false);

        _accessToken = issued.AccessToken;
        _tokenExpiresAt = issued.ExpiresAt;

        // M2.1：锁状态以平台令牌响应为准；未锁才尝试上报（解锁后下次换令牌会再报）。
        bool wasLocked = _permissionsLocked;
        _permissionsLocked = issued.PermissionsLocked;
        if (_permissionsLocked)
        {
            SetManifestStatus(PermissionManifestStatus.Locked, 0);
        }
        else
        {
            // 管理台刚解锁：允许本进程重新上报一次。
            if (wasLocked)
            {
                Interlocked.Exchange(ref _manifestAttempted, 0);
            }

            // 已上报过（成功/不可重试失败）时保留既有状态；仅首次或临时失败重试时置为待上报。
            if (Volatile.Read(ref _manifestAttempted) == 0)
            {
                SetManifestStatus(PermissionManifestStatus.Pending, 0);
            }

            await EnsurePermissionManifestAsync(opt, issued.AccessToken, token).ConfigureAwait(false);
        }

        return issued.AccessToken;
    }

    // 应用组广播触发的回拉统一加 0–5s 均匀随机抖动（设计 §6.5）：广播同刻到达全部实例，
    // 不抖动会把回拉变成对服务端的并发洪峰，撞限流后反而丢失真正的更新提示。
    private const int PullbackJitterMaxMs = 5000;

    /// <summary>0–5s 均匀随机抖动时长（回拉前等待）。</summary>
    internal static TimeSpan NextPullbackJitter() => TimeSpan.FromMilliseconds(Random.Shared.Next(PullbackJitterMaxMs + 1));

    /// <summary>
    /// 权限清单变更推送后的回拉：抖动 → 串行化到令牌闸门 → 强制换令牌复核 PermissionsLocked
    /// （不能用 <see cref="GetAccessTokenAsync"/>——缓存有效时早退，读不到新锁态），解锁则触发清单重报。
    /// 失败只记日志，下次换令牌或重连自然重试。
    /// </summary>
    private async Task RefreshManifestAfterPushAsync()
    {
        try
        {
            await Task.Delay(NextPullbackJitter()).ConfigureAwait(false);
            await _tokenGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                ServerClientOptions opt = LoadOptions();
                if (!opt.Enabled || opt.BaseUri is null || !opt.HasCredentials)
                {
                    return;
                }

                await LoginAndCacheAsync(opt, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _tokenGate.Release();
            }
        }
        catch (Exception exception)
        {
            AppLogger.Warn(
                $"权限清单变更回拉失败（下次换令牌或重连重试）：{exception.Message}",
                Source,
                category: LogCategory.External);
        }
    }

    /// <summary>
    /// M2.1：未锁定时上报一次应用权限清单。失败只记录状态，绝不影响设备连接；
    /// 临时失败（5xx/超时/网络）放开单飞标志，下轮换令牌或重连再试。
    /// </summary>
    private async Task EnsurePermissionManifestAsync(ServerClientOptions opt, string accessToken, CancellationToken token)
    {
        if (_permissionsLocked)
        {
            SetManifestStatus(PermissionManifestStatus.Locked, 0);
            return;
        }

        if (_manifestClient is null || opt.BaseUri is null)
        {
            SetManifestStatus(PermissionManifestStatus.Unlocked, 0);
            return;
        }

        if (Interlocked.CompareExchange(ref _manifestAttempted, 1, 0) != 0)
        {
            return;
        }

        try
        {
            PermissionManifestUploadResult result = await _manifestClient
                .UploadAsync(opt.BaseUri, opt.AppKey, accessToken, token)
                .ConfigureAwait(false);

            switch (result.Outcome)
            {
                case PermissionManifestUploadOutcome.Locked:
                case PermissionManifestUploadOutcome.AlreadyLocked:
                    _permissionsLocked = true;
                    SetManifestStatus(PermissionManifestStatus.Locked, 0);
                    AppLogger.Info("应用权限清单已锁定，本进程不再上报。", Source, category: LogCategory.External);
                    break;

                case PermissionManifestUploadOutcome.InvalidManifest:
                    SetManifestStatus(PermissionManifestStatus.UploadFailed, result.Code ?? 610);
                    AppLogger.Error(
                        $"应用权限清单被平台拒绝（码 {result.Code}）：{result.Message}；本进程不再重试，请修正清单后重启。",
                        Source,
                        category: LogCategory.Config);
                    break;

                case PermissionManifestUploadOutcome.Unauthorized:
                    SetManifestStatus(PermissionManifestStatus.UploadFailed, result.Code ?? 401);
                    AppLogger.Warn(
                        $"应用权限清单上报鉴权失败（码 {result.Code}）：检查应用 AppKey/ApiKey 与平台注册是否一致。",
                        Source,
                        category: LogCategory.Config);
                    break;

                case PermissionManifestUploadOutcome.NotFound:
                    SetManifestStatus(PermissionManifestStatus.UploadFailed, result.Code ?? 404);
                    AppLogger.Warn(
                        "应用权限清单上报失败：平台不存在该应用键，等待配置修正。",
                        Source,
                        category: LogCategory.Config);
                    break;

                default:
                    Interlocked.Exchange(ref _manifestAttempted, 0);
                    SetManifestStatus(PermissionManifestStatus.UploadFailed, result.Code ?? 0);
                    AppLogger.Warn(
                        $"应用权限清单上报暂时失败（码 {result.Code}），不影响设备连接，下次换令牌重试。",
                        Source,
                        category: LogCategory.External);
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _manifestAttempted, 0);
            throw;
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _manifestAttempted, 0);
            SetManifestStatus(PermissionManifestStatus.UploadFailed, 0);
            AppLogger.Warn(
                $"应用权限清单上报异常（不影响设备连接，下次换令牌重试）：{ex.Message}",
                Source,
                category: LogCategory.External);
        }
    }

    private void SetManifestStatus(PermissionManifestStatus status, int errorCode)
    {
        _manifestStatus = status;
        _manifestErrorCode = errorCode;
    }

    /// <summary>
    /// 默认平台 SDK 工厂：基地址取配置的 scheme+host+port（SDK 自行追加 <c>/api/v1</c>），
    /// 版本/RID 作为请求头供服务端版本门禁与渠道匹配；令牌请求超时收紧到 30 秒，避免监督循环被长超时拖住。
    /// </summary>
    internal static PlatformClient CreatePlatformClient(ServerClientOptions opt)
    {
        Uri baseUri = opt.BaseUri ?? throw new InvalidOperationException("服务器基地址未配置。");
        return new PlatformClient(new PlatformClientOptions
        {
            BaseUrl = baseUri.GetLeftPart(UriPartial.Authority),
            ClientVersion = AppInfoStore.Current.Version,
            RuntimeIdentifier = opt.RuntimeIdentifier,
            Timeout = TimeSpan.FromSeconds(30),
        });
    }

    private static ServerConnectionSettings LoadSettings() => ConfigManager.Instance.Get<ServerConnectionSettings>();

    private static bool HasCredentials(ServerConnectionSettings s) =>
        !string.IsNullOrWhiteSpace(s.AppKey) && !string.IsNullOrWhiteSpace(s.ApiKey);

    private static ServerClientOptions LoadOptions() => ServerClientOptions.From(LoadSettings());

    /// <summary>
    /// 重连退避（阶段 4 D2：公式收口到 <see cref="RetryPolicy"/>，监督循环的架构按设计保留不动）。
    /// 与原实现的唯一差别：首试（attempt &lt;= 0）不再原样返回基数，而是同样夹到 <see cref="MaxBackoff"/>，
    /// 避开把 ReconnectBaseDelay 写得比封顶还大时“越配越大”的行为。
    /// </summary>
    private static TimeSpan ComputeBackoff(TimeSpan baseDelay, int attempt) =>
        RetryPolicy.ExponentialBackoff(baseDelay, attempt, MaxBackoff);

    private void OnConfigChanged(object? sender, ConfigChangedEventArgs e)
    {
        if (e.ConfigType != typeof(ServerConnectionSettings))
        {
            return;
        }

        try
        {
            // 配置变更后允许对新 AppKey/凭据重新上报一次（重复上报由平台 612 兜底）。
            Interlocked.Exchange(ref _manifestAttempted, 0);

            ServerClientOptions opt = LoadOptions();
            if (!opt.Enabled)
            {
                SetManifestStatus(PermissionManifestStatus.Unknown, 0);
                StopSupervisor();
            }
            else
            {
                EnsureStarted(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"处理服务器连接配置变更失败：{ex.Message}", ex, Source, category: LogCategory.Config);
        }
    }

    private void SetState(ServerConnectionState value)
    {
        if (_state.Current != value)
        {
            _state.OnNext(value);
        }
    }

    public void Dispose()
    {
        ConfigManager.Instance.ConfigChanged -= OnConfigChanged;
        _appStop.Cancel();
        lock (_gate)
        {
            _linkedCts?.Cancel();
        }

        try
        {
            _supervisorTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // 退出期忽略等待异常
        }

        _tokenGate.Dispose();
        _state.OnCompleted();
        _appStop.Dispose();
        lock (_gate)
        {
            _linkedCts?.Dispose();
            _linkedCts = null;
        }
    }
}
