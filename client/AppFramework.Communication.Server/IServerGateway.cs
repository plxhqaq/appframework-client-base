using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;
using Platform.Contracts.Devices;

namespace AppFramework.Communication.Server;

/// <summary>
/// 客户端到服务端的统一网关（ST-11 提供 HTTP + SignalR 实现）。
/// 暴露连接状态可观察流，供状态指示灯（C1）与"离线即禁用依赖服务器功能"的门禁使用。
/// </summary>
public interface IServerGateway
{
    /// <summary>当前连接状态。</summary>
    ServerConnectionState State { get; }

    /// <summary>连接状态变化流（含初始值）。</summary>
    IObservable<ServerConnectionState> ObserveState();

    /// <summary>是否在线（已连接且鉴权通过）。</summary>
    bool IsOnline { get; }

    /// <summary>
    /// 本机期望反映给服务端的工位状态镜像（Idle=待机 / Online=运行），由高层（App 层备份协调器）
    /// 依据真实状态机写入；心跳会携带此值上报，使服务端门禁与心跳不再互相覆盖。
    /// 默认 <see cref="DeviceOnlineStatus.Online"/>（未接入状态源时的安全侧取值）。
    /// </summary>
    DeviceOnlineStatus StationStatus { get; set; }

    /// <summary>
    /// 注册后平台分配的安装实例 Guid（未连接/未注册成功时为 null）。
    /// 备份上传/列表以安装实例归属本机（同机不同应用互不串号）。
    /// </summary>
    Guid? ServerInstallationId { get; }

    /// <summary>注册后平台分配的物理节点 Guid（同机多应用共享；未注册时为 null）。</summary>
    Guid? ServerNodeId { get; }

    /// <summary>
    /// 本机设备显示名（自定义设备名 + 机器名；未填自定义名时为机器名）。
    /// 备份上传命名与界面展示用此值。
    /// </summary>
    string DeviceName { get; }

    /// <summary>
    /// 按配置发起连接/重连：确保监督循环在跑即返回，不代表已连上
    /// （连接结果与断线重试经 <see cref="ObserveState"/> 透出，勿 await 本方法等在线）。
    /// </summary>
    Task ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 配置保存后按新值重连：停掉当前监督循环与 Hub，等旧循环退出后再启动。
    /// 用于设置页在程序内改地址/凭据（配置监听只对外部文件变更生效）。
    /// </summary>
    Task ReconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>断开连接。</summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 单次密钥/扫码登录是否可用：平台 REST 已配置且连接开关打开。
    /// 与设备 Hub 连接状态无关——这两个入口是平台匿名 REST 端点，登录页/解锁弹窗据此显示入口。
    /// </summary>
    bool IsSingleLoginAvailable { get; }

    /// <summary>
    /// 凭现场签发的 6 位单次密钥向平台兑换临时会话
    /// （<c>POST /api/v1/identity/singlekey/redeem</c>，匿名入口）。网关内部自带设备指纹/机器码。
    /// 只返回临时身份自述与到期时间，不占用网关的 M2M 令牌缓存。
    /// 未启用/离线/密钥无效/兑换失败时返回 null（不抛）。
    /// </summary>
    Task<SingleLoginSessionInfo?> RedeemSingleLoginKeyAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// 用服务器账号口令登录（<c>POST /api/v1/identity/login</c>），返回该用户的角色与权限。
    /// 供本地用户未命中时的在线兜底：连接关闭、未配置 AppKey、口令错误或请求失败均返回 null（不抛）。
    /// 不占用网关的 M2M 令牌缓存。
    /// </summary>
    Task<SingleLoginSessionInfo?> SignInWithPasswordAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 应用权限清单只读状态（M2.1）：以 M2M 令牌响应的 <c>permissionsLocked</c> 与本次上报结果为准。
    /// 仅供设置页展示，不提供锁定/解锁操作（锁定/解锁只在平台管理台执行）。
    /// </summary>
    PermissionManifestStatus PermissionManifestStatus { get; }

    /// <summary>权限清单上报失败的平台码/HTTP 状态；无失败时为 null。</summary>
    int? PermissionManifestErrorCode { get; }

    /// <summary>
    /// REST 基地址（取设置页当前配置）；未配置/连接开关关闭/地址非法时为 null，
    /// 供 <see cref="UpdateClient"/> 等 HTTP 消费方拼端点（ST-12）。
    /// </summary>
    Uri? RestBaseUri { get; }

    /// <summary>
    /// 取设备接入口令（Bearer，平台 M2M 服务令牌）：优先复用监督循环换到的令牌，
    /// 快过期/缺失时按配置的 AppKey/ApiKey 再换一次（M2M 无刷新令牌）。
    /// 连接开关关闭、端点非法、凭据缺失或换令牌失败时返回 null（不抛，调用方按“不可用”处理）。
    /// </summary>
    Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    // ==== ST-13 配置/档案下发与设备状态上报（SignalR 双向）====

    /// <summary>
    /// 收到服务端下发的配置/档案指令（<see cref="DeviceHubEvents.ConfigPush"/>）时触发。
    /// 回调可能在 SignalR 后台线程执行；应用/回执由高层（App 层）订阅处理（本层不碰业务/档案/工位）。
    /// 未连接或断开期间不会触发。
    /// </summary>
    event Action<ConfigPushCommand>? PushConfigReceived;

    /// <summary>
    /// 收到服务端重启指令（<see cref="DeviceHubEvents.Restart"/>）时触发（回调线程同上）。
    /// </summary>
    event Action<RestartCommand>? RestartReceived;

    // ==== 扫码登录（平台 REST）====

    /// <summary>
    /// 创建平台扫码登录会话（<c>POST /api/v1/identity/qr/sessions</c>，匿名入口），
    /// 返回二维码载荷（管理台审批页链接，服务端可能纯 http 部署，故 http/https 都要支持）；
    /// 未启用/离线/创建失败时返回 null（不抛）。
    /// 审批是否为真以 <see cref="WaitForQrLoginAsync"/> 的轮询结果为准。
    /// </summary>
    Task<string?> BeginQrLoginAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 轮询扫码会话直至审批通过/拒绝/过期/超时（平台侧推送只作提示，客户端一律以轮询为准）。
    /// 通过返回临时会话自述；无效载荷、拒绝、过期、超时与失败均返回 null（不抛）。
    /// </summary>
    Task<SingleLoginSessionInfo?> WaitForQrLoginAsync(string payload, int timeoutSeconds, CancellationToken cancellationToken = default);

    /// <summary>
    /// 放弃本次扫码会话（离开扫码页、刷新码、关窗时调用）：通知平台把仍待审批的会话置为取消，
    /// 管理台待审批列表随即移除该单，避免留下可被反复审批的幽灵单。
    /// 幂等且尽力而为：载荷无效、未启用、离线、已处理或请求失败都静默返回（不抛）。
    /// </summary>
    Task CancelQrLoginAsync(string payload, CancellationToken cancellationToken = default);

    /// <summary>
    /// 收到服务端下发的授权变更时触发（回调线程同上）。
    /// 平台设备 Hub 定向推送本机该应用的授权变更（签发/续期/吊销），推送只是提示；
    /// 只告知“有变更”这一事实：载荷里的日期/编号仅供提示文案，判定一律由授权服务重新拉取并验签快照。
    /// </summary>
    event Action<LicenseChangedCommand>? LicenseChangedReceived;

    /// <summary>
    /// 收到安装实例被服务端停用（<see cref="DeviceHubEvents.InstallationDisabled"/>）时触发（回调线程同上）。
    /// 网关同时置 <see cref="ServerConnectionState.Disabled"/> 并把重连退避拉长到 ≥5 分钟；
    /// Reason 供 UI 明示原因。重新启用后由长退避轮询自动恢复。
    /// </summary>
    event Action<InstallationDisabledCommand>? InstallationDisabledReceived;

    /// <summary>
    /// 收到物理节点被服务端停用（<see cref="DeviceHubEvents.NodeDisabled"/>）时触发（回调线程同上）。
    /// 停用是硬件级：同机全部应用都会断线；网关行为与 <see cref="InstallationDisabledReceived"/> 相同。
    /// </summary>
    event Action<NodeDisabledCommand>? NodeDisabledReceived;

    /// <summary>
    /// 收到用户会话被吊销（<see cref="DeviceHubEvents.UserSessionRevoked"/>）时触发（回调线程同上）。
    /// 推送只是提示：登录服务比对本地会话归属（UserId）命中才登出；
    /// 不配合的旧访问令牌由服务端 epoch 守卫在 ≤30s 内全路径 401 兜底。
    /// </summary>
    event Action<UserSessionRevokedCommand>? UserSessionRevokedReceived;

    /// <summary>
    /// 收到应用发布新版本（<see cref="DeviceHubEvents.ReleasePublished"/>，应用组广播）时触发（回调线程同上）。
    /// 推送只是提示：消费方应在 0–5s 随机抖动后回拉版本 check，是否有更新以接口结果为准。
    /// </summary>
    event Action<ReleasePublishedCommand>? ReleasePublishedReceived;

    /// <summary>
    /// 收到客户端可见文档变更（<see cref="DeviceHubEvents.DocumentChanged"/>，应用组广播）时触发（回调线程同上）。
    /// 推送只是提示：消费方应在 0–5s 随机抖动后回拉文档 manifest。
    /// </summary>
    event Action<DocumentChangedCommand>? DocumentChangedReceived;

    /// <summary>
    /// 收到应用权限清单变更（<see cref="DeviceHubEvents.PermissionManifestChanged"/>，应用组广播）时触发（回调线程同上）。
    /// 网关内部已做抖动 + 强制令牌交换复核锁定态并重报清单；本事件仅供 UI 感知，载荷不作为事实。
    /// </summary>
    event Action<PermissionManifestChangedCommand>? PermissionManifestChangedReceived;

    /// <summary>
    /// 上报本机待机/运行状态镜像（<see cref="DeviceHubMethods.ReportStationState"/>，供平台下发门禁使用）。
    /// 未连接时静默 no-op（不抛）。
    /// </summary>
    Task ReportStationStateAsync(DeviceOnlineStatus status, CancellationToken cancellationToken = default);

    /// <summary>
    /// 回执配置/档案下发的应用结果（<see cref="DeviceHubMethods.AcknowledgeConfigPush"/>，按 BackupId 关联）。未连接时静默 no-op。
    /// </summary>
    Task ReportConfigPushAckAsync(ConfigPushAck ack, CancellationToken cancellationToken = default);
}
