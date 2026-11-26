namespace AppFramework.Server.Shared.Contracts;

/// <summary>
/// 安装实例被服务端停用（平台设备 Hub <c>InstallationDisabled</c> 映射到旧门面）。
/// 随后服务端强制断线；网关置 Disabled 并拉长退避，UI 据 <see cref="Reason"/> 明示原因。
/// </summary>
public sealed record InstallationDisabledCommand(
    Guid InstallationId,
    string? Reason,
    DateTimeOffset OccurredAt);

/// <summary>
/// 物理节点被服务端停用（平台设备 Hub <c>NodeDisabled</c> 映射到旧门面）。
/// 停用是硬件级：同机全部应用的连接都会断线，处理与 <see cref="InstallationDisabledCommand"/> 相同。
/// </summary>
public sealed record NodeDisabledCommand(
    Guid NodeId,
    string? Reason,
    DateTimeOffset OccurredAt);

/// <summary>
/// 用户会话被吊销（平台设备 Hub <c>UserSessionRevoked</c> 映射到旧门面）。
/// 推送只是提示：比对本地会话归属命中才登出；不配合者由服务端 epoch 守卫在 ≤30s 内封死全部路径。
/// </summary>
public sealed record UserSessionRevokedCommand(
    string AppKey,
    Guid UserId,
    Guid? InstallGuid,
    Guid? SessionId,
    string Reason,
    DateTimeOffset OccurredAt);

/// <summary>
/// 服务端发布了新版本（平台设备 Hub app 组 <c>ReleasePublished</c> 映射到旧门面）。
/// 推送只是提示：网关/高层按 0–5s 随机抖动回拉 <c>versions/check</c>，是否可更新以检查结果为准。
/// </summary>
public sealed record ReleasePublishedCommand(
    string AppKey,
    string ChannelKey,
    string Version);

/// <summary>
/// 客户端可见文档有变更（平台设备 Hub app 组 <c>DocumentChanged</c> 映射到旧门面）。
/// 提示文档同步服务抖动后重拉清单并增量落盘；未连接/丢失由上线全量对账兜底。
/// </summary>
public sealed record DocumentChangedCommand(
    string AppKey,
    string CollectionKey);

/// <summary>
/// 应用权限清单在管理端发生变更/解锁（平台设备 Hub app 组 <c>PermissionManifestChanged</c> 映射到旧门面）。
/// 网关抖动后强制换一次服务令牌读取权威锁定状态；解锁窗口内才尝试唯一一次上报。
/// </summary>
public sealed record PermissionManifestChangedCommand(
    string AppKey,
    bool Locked,
    DateTimeOffset OccurredAt);
