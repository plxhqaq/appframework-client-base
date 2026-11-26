using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;
using Platform.Contracts.Devices;

namespace AppFramework.Communication.Server;

/// <summary>
/// 旧客户端网关契约（<see cref="IServerGateway"/> 暴露的 DTO）与平台设备 Hub 契约的适配层。
/// <para>
/// 网络帧一律用平台 <see cref="DeviceRegistrationRequest"/> 等类型：设备身份字段改名、
/// 在线/报警/种类由数字枚举改成字符串词表、回执字段 <c>Success</c> 改成 <c>Succeeded</c>，
/// 均由本类集中转换，使旧 UI/备份协调器不必跟随平台契约改动。
/// </para>
/// </summary>
internal static class PlatformDeviceContractAdapter
{
    /// <summary>注册帧：设备身份要素原样上报；自动名为客户端机器名，自定义名来自连接设置。</summary>
    public static DeviceRegistrationRequest ToRegistration(
        DeviceIdentity identity,
        string displayName,
        string? ipAddress,
        string? branch,
        int? heartbeatSeconds,
        string? customName = null) =>
        new(
            identity,
            displayName,
            ipAddress,
            branch,
            heartbeatSeconds,
            customName);

    /// <summary>
    /// 心跳帧：平台把综合状态落成「在线 + 工位」两列，词表见
    /// <see cref="DeviceHeartbeatStatuses"/>。报警级别沿用旧客户端当前唯一取值「无报警」。
    /// </summary>
    public static DeviceHeartbeatRequest ToHeartbeat(DeviceOnlineStatus status, DateTimeOffset timestamp) =>
        new(ToHeartbeatStatus(status), DeviceAlarmLevels.None, null, timestamp);

    /// <summary>旧在线状态枚举 → 平台心跳状态词表。</summary>
    public static string ToHeartbeatStatus(DeviceOnlineStatus status) => status switch
    {
        DeviceOnlineStatus.Idle => DeviceHeartbeatStatuses.Idle,
        DeviceOnlineStatus.Offline => DeviceHeartbeatStatuses.Offline,
        _ => DeviceHeartbeatStatuses.Online,
    };

    /// <summary>
    /// 工位状态帧：平台词表只有 <c>idle</c>/<c>online</c>，离线由心跳超时表达；
    /// 故 <see cref="DeviceOnlineStatus.Offline"/> 归一到 <c>online</c>（该值只在连接存续期内上报）。
    /// </summary>
    public static DeviceStationStateRequest ToStationState(DeviceOnlineStatus status) =>
        new(status == DeviceOnlineStatus.Idle ? DeviceStationStatuses.Idle : DeviceStationStatuses.Online);

    /// <summary>下发回执：字段 <c>Success</c> → <c>Succeeded</c>。</summary>
    public static DeviceConfigPushAck ToAck(ConfigPushAck ack) =>
        new(ack.BackupId, ack.Success, ack.Message);

    /// <summary>下发命令：种类词表 → 旧枚举，其余字段原样透传给高层业务。</summary>
    public static ConfigPushCommand ToPushCommand(DeviceConfigPush push) =>
        new(
            push.BackupId,
            ToPayloadKind(push.Kind),
            push.PayloadJson,
            push.DownloadUrl,
            push.Sha256,
            push.RestartAfterApply,
            push.Branch);

    /// <summary>平台种类词表 → 旧载荷枚举；未知值按配置处理（旧服务端也只会发这两种）。</summary>
    public static BackupPayloadKind ToPayloadKind(string? kind) =>
        string.Equals(kind, DeviceConfigKinds.Profile, StringComparison.OrdinalIgnoreCase)
            ? BackupPayloadKind.Profile
            : BackupPayloadKind.Config;

    /// <summary>重启命令：平台记录 → 旧记录（仅原因字段）。</summary>
    public static RestartCommand ToRestartCommand(DeviceRestart restart) =>
        new(restart.Reason);

    /// <summary>
    /// 授权变更通知：平台记录 → 旧门面指令。载荷只作提示分流，
    /// 客户端收到后一律重新拉取 /status 并验签在线快照（LicenseMonitorService 去抖复检）。
    /// </summary>
    public static LicenseChangedCommand ToLicenseChanged(LicenseChangedNotification notification)
    {
        bool revoked = string.Equals(
            notification.Reason, LicenseChangedNotification.ReasonRevoked, StringComparison.Ordinal);
        return new LicenseChangedCommand(
            Guid.Empty,
            revoked ? LicenseStatusKind.Revoked : LicenseStatusKind.Active,
            LicenseKind.Official,
            null,
            null,
            null,
            revoked ? LicenseChangeAction.Revoked : LicenseChangeAction.Changed);
    }

    /// <summary>安装实例停用事件：字段直通旧门面，Reason 供 UI 明示。</summary>
    public static InstallationDisabledCommand ToInstallationDisabled(InstallationDisabledNotification notification) =>
        new(notification.InstallationId, notification.Reason, notification.OccurredAt);

    /// <summary>物理节点停用事件：字段直通旧门面，Reason 供 UI 明示。</summary>
    public static NodeDisabledCommand ToNodeDisabled(NodeDisabledNotification notification) =>
        new(notification.NodeId, notification.Reason, notification.OccurredAt);

    /// <summary>会话吊销事件：字段直通旧门面，归属比对由登录服务完成。</summary>
    public static UserSessionRevokedCommand ToUserSessionRevoked(UserSessionRevokedNotification notification) =>
        new(notification.AppKey, notification.UserId, notification.InstallGuid, notification.SessionId,
            notification.Reason, notification.OccurredAt);

    /// <summary>版本发布事件：字段直通旧门面，是否更新以回拉 check 为准。</summary>
    public static ReleasePublishedCommand ToReleasePublished(ReleasePublishedNotification notification) =>
        new(notification.AppKey, notification.ChannelKey, notification.Version);

    /// <summary>文档变更事件：字段直通旧门面，集合键供回拉 manifest 定位。</summary>
    public static DocumentChangedCommand ToDocumentChanged(DocumentChangedNotification notification) =>
        new(notification.AppKey, notification.CollectionKey);

    /// <summary>权限清单变更事件：字段直通旧门面，锁定态由强制令牌交换复核。</summary>
    public static PermissionManifestChangedCommand ToPermissionManifestChanged(
        PermissionManifestChangedNotification notification) =>
        new(notification.AppKey, notification.Locked, notification.OccurredAt);
}
