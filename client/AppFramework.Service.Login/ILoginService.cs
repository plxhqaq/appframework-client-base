using AppFramework.Entity.SysUserManage.Dto;

namespace AppFramework.Service.Login;

/// <summary>
/// 登录服务门面（ST-10 提供实现）。集中承载登录/注销/切换与单次密钥登录，
/// 从现有 AppFramework.ViewModels.SysUser.LoginViewModel 迁移，行为保持一致。
/// </summary>
public interface ILoginService
{
    /// <summary>是否已登录。</summary>
    bool IsLoggedIn { get; }

    /// <summary>当前是否为单次密钥临时会话（仅内存态，不可被记住登录状态恢复）。</summary>
    bool IsTemporarySession { get; }

    /// <summary>临时会话剩余时间（非临时会话为 null）。</summary>
    TimeSpan? TemporaryRemaining { get; }

    /// <summary>临时会话到期（自动注销前触发，供 UI 刷新剩余时间/提示）。</summary>
    event Action? TemporarySessionExpired;

    /// <summary>
    /// 使用用户名密码登录（等价现有 ExecuteLogin）。<paramref name="ignoreSettings"/> 对应无密码/切换登录跳过登录设置校验；
    /// <paramref name="rememberUser"/> 对应登录页“记住用户”勾选。
    /// 本地优先：本地未命中且服务器在线时，再尝试服务器账号（成功后仅内存态登录，不写本地用户表/记住用户）。
    /// </summary>
    Task<LoginOutcome> LoginAsync(string userName, string password, bool ignoreSettings = false, bool rememberUser = false, CancellationToken cancellationToken = default);

    /// <summary>查询可用（已启用）的无密码用户，供登录页决定直接登录或展示选择抽屉（等价现有 NoPasswordLogin 的数据部分）。</summary>
    Task<NoPasswordLoginResult> QueryNoPasswordUsersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 使用服务器单次密钥登录（S8/C3）：成功后以密钥签发人的服务器用户名、角色与权限登录，到期自动注销。
    /// 会话仅存内存：不写本地用户表、不写登录设置（与「记住用户/下次自动登录」互不相干），重启软件即失效。
    /// </summary>
    Task<LoginOutcome> LoginWithSingleKeyAsync(string key, CancellationToken cancellationToken = default);

    // ==== 扫码登录（触摸屏无键盘设备）====

    /// <summary>
    /// 发起一次扫码登录：在平台创建待审批会话，返回待编码为二维码的载荷文本
    /// （管理台审批页链接，服务端可能纯 http 部署）。未连接服务器时返回 null（登录页据此隐藏/提示扫码页签）。
    /// </summary>
    Task<string?> StartQrLoginAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 等待扫码登录被管理端审批：以审批人的服务器用户名、角色与权限登录
    /// （仅内存态、到期自动注销、重启失效）。超时/取消/失败返回失败结果。
    /// </summary>
    Task<LoginOutcome> WaitForQrLoginAsync(string payload, int timeoutSeconds, CancellationToken cancellationToken = default);

    /// <summary>
    /// 放弃本次扫码（离开扫码页、刷新码、关窗）：通知平台取消仍待审批的会话，管理台待审批列表随即移除该单。
    /// 幂等、尽力而为：不抛异常，失败最多留一张待审批单（服务端会自然过期）。
    /// </summary>
    Task CancelQrLoginAsync(string payload, CancellationToken cancellationToken = default);

    /// <summary>注销当前登录（含临时会话：取消倒计时并恢复默认无权限）。</summary>
    Task LogoutAsync(CancellationToken cancellationToken = default);

    /// <summary>单次密钥/扫码区可用性流（平台 REST 已配置为 true，与设备 Hub 是否在线无关；无网关实现时恒为 false）。含初始值。</summary>
    IObservable<bool> ObserveSingleLoginAvailable();
}

/// <summary>登录结果。</summary>
/// <param name="Success">是否成功。</param>
/// <param name="Message">失败原因或提示（已本地化）。</param>
/// <param name="IsTemporary">是否为单次密钥临时会话（超级管理员）。</param>
/// <param name="ExpiresAt">临时会话到期时间（非临时为 null）。</param>
public readonly record struct LoginOutcome(bool Success, string? Message, bool IsTemporary, DateTimeOffset? ExpiresAt);

/// <summary>无密码用户查询结果。</summary>
/// <param name="Success">查询是否成功（数据库连接正常）。</param>
/// <param name="Message">失败提示（已本地化）；成功为 null。</param>
/// <param name="Users">已启用的无密码用户列表。</param>
public readonly record struct NoPasswordLoginResult(bool Success, string? Message, IReadOnlyList<SysUserDto> Users);
