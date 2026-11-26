namespace AppFramework.Communication.Server;

/// <summary>
/// 单次密钥/扫码登录的临时会话（平台 <c>TemporarySessionResponse</c> 的客户端投影）。
/// 只承载登录所需的主体自述；临时访问令牌不并入网关的 M2M 令牌缓存——与迁移前一致，登录态只用于本地解锁。
/// </summary>
public sealed record SingleLoginSessionInfo(
    Guid UserId,
    string UserName,
    string? DisplayName,
    IReadOnlyList<string> RoleNames,
    IReadOnlyList<string> Permissions,
    DateTimeOffset ExpiresAt);
