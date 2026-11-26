using AppFramework.Communication.Server;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Service.Login.OperationLog;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Signals;

namespace AppFramework.Service.Login;

/// <summary>
/// <see cref="ILoginService"/> 实现：从 <c>LoginViewModel</c> 迁移用户名密码/无密码/记住用户三类登录（行为等价），
/// 并新增单次密钥/扫码登录（服务器签发人或审批人身份、到期自动注销）。
/// 用户名密码流程本地优先；在线时本地未命中会再尝试服务器账号，成功后仅做内存态登录。
/// </summary>
public sealed class LoginService : ILoginService, IDisposable
{
    private readonly ISysUserService _sysUserService;
    private readonly SysSharedResources _sysSharedResources;
    private readonly IServiceProvider _serviceProvider;

    private SingleLoginSession? _session;

    // W2 会话吊销：服务器登录（单次密钥/扫码/服务器账号）记住平台用户主键，
    // 命中 UserSessionRevoked 推送才走登出；本地账号登录/登出即清空，绝不误伤。
    private Guid? _serverUserId;
    private IServerGateway? _revokedHookedGateway;

    public LoginService(ISysUserService sysUserService, SysSharedResources sysSharedResources, IServiceProvider serviceProvider)
    {
        _sysUserService = sysUserService;
        _sysSharedResources = sysSharedResources;
        _serviceProvider = serviceProvider;
    }

    /// <inheritdoc/>
    public bool IsLoggedIn => _sysSharedResources.NowLoginUser is not null;

    /// <inheritdoc/>
    public bool IsTemporarySession => _session is not null;

    /// <inheritdoc/>
    public TimeSpan? TemporaryRemaining => _session?.Remaining;

    /// <inheritdoc/>
    public event Action? TemporarySessionExpired;

    /// <inheritdoc/>
    public async Task<LoginOutcome> LoginAsync(string userName, string password, bool ignoreSettings = false, bool rememberUser = false, CancellationToken cancellationToken = default)
    {
        try
        {
            // 验证用户名和密码不为空（对照迁移前）
            if (userName is null)
            {
                return Fail(LanguageManager.Instance["LIV_EnterUserNamePrompt"]);
            }

            if (password is null)
            {
                return Fail(LanguageManager.Instance["LIV_EnterPasswordPrompt"]);
            }

            if (!ignoreSettings)
            {
                // 两个开关各自独立：禁用「空用户名」不影响操作员这类「有用户名、无密码」的账户登录，
                // 也不影响单次密钥登录（它不经过用户名密码校验分支）。
                SysLoginSettingDto setting = _sysSharedResources.NowSysLoginSetting;
                if (!setting.IsAllowEmptyUserName && string.IsNullOrEmpty(userName))
                {
                    return Fail(LanguageManager.Instance["LIV_UserNameCannotBeEmptyText"]);
                }
                if (!setting.IsAllowEmptyPassword && string.IsNullOrEmpty(password))
                {
                    return Fail(LanguageManager.Instance["LIV_PasswordCannotBeEmptyText"]);
                }
            }

            // 使用 ISysUserService 的 VerifySysUser 验证登录
            ServiceOperateResult<bool> result = _sysUserService.VerifySysUser(userName, password, out SysUserDto? sysUserDto);
            if (result.IsSuccess)
            {
                if (result.Data && sysUserDto != null)
                {
                    if (sysUserDto.IsEnable)
                    {
                        if (_sysSharedResources.NowLoginUser != null && _sysSharedResources.NowLoginUser.Equals(sysUserDto))
                        {
                            return Fail(LanguageManager.Instance["LIV_UserAlreadyLoggedInText"]);
                        }

                        // 记住用户写入登录设置（对照迁移前）
                        _sysSharedResources.NowSysLoginSetting.RememberUser = rememberUser ? sysUserDto : null;
                        ServiceOperateResult<int> temp = _sysUserService.UpdateSysLoginSetting(_sysSharedResources.NowSysLoginSetting);
                        if (!temp.IsSuccess)
                        {
                            AppLogger.Error($"{LanguageManager.Instance["LIV_UpdateSysLoginSettingFailedLogPrefix"]}{temp.Message}", temp.Exception, category: LogCategory.Security);
                        }

                        // 赋值触发登录事件与权限重算（既有语义路径，会更新登录次数/最后登录时间）
                        CancelSession();
                        _serverUserId = null;
                        _sysSharedResources.NowLoginUser = sysUserDto;
                        // ST-15 审计：普通登录（身份已在 NowLoginUser 上，LogAction 自动补齐）
                        Audit(OperationAction.Login, sysUserDto.UserName, rememberUser ? "登录（记住用户）" : "登录");
                        return new LoginOutcome(true, null, false, null);
                    }

                    return Fail(LanguageManager.Instance["LIV_UserDisabledText"]);
                }

                // 本地未命中才尝试服务器账号；本地库故障、用户被禁用等分支保持原语义。
                LoginOutcome? remote = await TryServerLoginAsync(userName, password, cancellationToken).ConfigureAwait(false);
                if (remote is not null)
                {
                    return remote.Value;
                }

                string failPrefix = string.Format(LanguageManager.Instance["LIV_UserLoginFailedLogFormat"], userName);
                AppLogger.Warn($"{failPrefix}{LanguageManager.Instance["LIV_InvalidUserNameOrPasswordText"]}", "System", category: LogCategory.Security);
                return Fail(LanguageManager.Instance["LIV_InvalidUserNameOrPasswordText"]);
            }

            string dbPrefix = string.Format(LanguageManager.Instance["LIV_UserLoginFailedLogFormat"], userName);
            AppLogger.Error($"{dbPrefix}{LanguageManager.Instance["LIV_DatabaseConnectionFailedText"]}：{result.Message}", result.Exception, category: LogCategory.Security);
            return Fail(LanguageManager.Instance["LIV_DatabaseConnectionFailedText"]);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"{LanguageManager.Instance["LIV_UserLoginExceptionPrefix"]}{ex.Message}", ex, "System", category: LogCategory.Security);
            return Fail($"{LanguageManager.Instance["LIV_LoginFailedExceptionPrefix"]}{ex.Message}");
        }
    }

    /// <inheritdoc/>
    public Task<NoPasswordLoginResult> QueryNoPasswordUsersAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            ServiceOperateResult<List<SysUserDto>> users = _sysUserService.QueryNoPasswordSysUsers();
            if (users.IsSuccess)
            {
                List<SysUserDto> userlist = users.Data.Where(x => x.IsEnable).ToList();
                return Task.FromResult(new NoPasswordLoginResult(true, null, userlist));
            }

            AppLogger.Error($"{LanguageManager.Instance["LIV_NoPasswordLoginFailedDbConnectPrefix"]}{users.Message}", users.Exception, category: LogCategory.Security);
            return Task.FromResult(new NoPasswordLoginResult(false, LanguageManager.Instance["LIV_DatabaseConnectionFailedText"], Array.Empty<SysUserDto>()));
        }
        catch (Exception ex)
        {
            string msg = $"{LanguageManager.Instance["LIV_NoPasswordLoginExceptionPrefix"]}{ex.Message}";
            AppLogger.Error($"{LanguageManager.Instance["LIV_NoPasswordLoginExceptionPrefix"]}{ex.Message}", ex, "System", category: LogCategory.Security);
            return Task.FromResult(new NoPasswordLoginResult(false, msg, Array.Empty<SysUserDto>()));
        }
    }

    /// <inheritdoc/>
    public async Task<LoginOutcome> LoginWithSingleKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        // 单次密钥会话全程不碰登录设置（记住用户/默认用户/自动退出用户）与本地用户表：
        // 临时用户主键来自平台临时会话、在本地库里没有对应行，因此重启后 Initialize() 无从恢复，
        // 会话只会随进程结束而消失（需求：密钥登录重启软件不能被记忆登录状态）。
        IServerGateway? gateway = GetGateway();
        if (gateway is null)
        {
            return Fail(SingleLoginText("LIV_SingleLoginUnavailableText", "服务器单次登录不可用（未连接服务器）。"));
        }

        try
        {
            SingleLoginSessionInfo? tempSession = await gateway.RedeemSingleLoginKeyAsync(key, cancellationToken).ConfigureAwait(false);
            if (tempSession is null)
            {
                return Fail(SingleLoginText("LIV_SingleLoginFailedText", "单次密钥无效或已过期，登录失败。"));
            }

            SysUserDto serverUser = BuildServerUser(tempSession);

            CancelSession();
            // 旁路赋值：仅内存态，不写本地用户表
            _sysSharedResources.ApplyEphemeralLogin(serverUser);

            var session = new SingleLoginSession(tempSession.ExpiresAt);
            session.Expired += OnSessionExpired;
            _session = session;
            AdoptServerIdentity(gateway, tempSession.UserId);

            // ST-15 审计：单次密钥登录（服务器签发人身份；IsTemporary 由 IsEphemeralLogin 即时反映）
            Audit(OperationAction.SingleLogin, serverUser.UserName, $"单次密钥登录，到期 {tempSession.ExpiresAt:yyyy-MM-dd HH:mm:ss} UTC");
            return new LoginOutcome(true, null, true, tempSession.ExpiresAt);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"{LanguageManager.Instance["LIV_UserLoginExceptionPrefix"]}{ex.Message}", ex, "System", category: LogCategory.Security);
            return Fail($"{LanguageManager.Instance["LIV_LoginFailedExceptionPrefix"]}{ex.Message}");
        }
    }

    /// <inheritdoc/>
    public async Task<string?> StartQrLoginAsync(CancellationToken cancellationToken = default)
    {
        // 平台扫码会话：二维码载荷是管理台审批页链接，审批结果由轮询确认（推送只作提示）。
        IServerGateway? gateway = GetGateway();
        return gateway is null
            ? null
            : await gateway.BeginQrLoginAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<LoginOutcome> WaitForQrLoginAsync(string payload, int timeoutSeconds, CancellationToken cancellationToken = default)
    {
        IServerGateway? gateway = GetGateway();
        if (gateway is null)
        {
            return Fail(SingleLoginText("LIV_SingleLoginUnavailableText", "服务器单次登录不可用（未连接服务器）。"));
        }

        try
        {
            SingleLoginSessionInfo? tempSession = await gateway
                .WaitForQrLoginAsync(payload, timeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
            if (tempSession is null)
            {
                return Fail(SingleLoginText("LIV_QrLoginTimeoutText", "扫码登录等待已超时或已取消，请刷新二维码重试。"));
            }

            // 与单次密钥同构：服务器审批人身份全程不碰登录设置与本地用户表，仅内存态、重启失效。
            SysUserDto serverUser = BuildServerUser(tempSession);

            CancelSession();
            _sysSharedResources.ApplyEphemeralLogin(serverUser);

            var session = new SingleLoginSession(tempSession.ExpiresAt);
            session.Expired += OnSessionExpired;
            _session = session;
            AdoptServerIdentity(gateway, tempSession.UserId);

            Audit(OperationAction.SingleLogin, serverUser.UserName, $"扫码登录，到期 {tempSession.ExpiresAt:yyyy-MM-dd HH:mm:ss} UTC");
            return new LoginOutcome(true, null, true, tempSession.ExpiresAt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 停码/离页主动取消等待是正常控制流，不按登录异常记录（否则日志里满是“用户登录异常：A task was canceled”）。
            return Fail(SingleLoginText("LIV_QrLoginTimeoutText", "扫码登录等待已超时或已取消，请刷新二维码重试。"));
        }
        catch (Exception ex)
        {
            AppLogger.Error($"{LanguageManager.Instance["LIV_UserLoginExceptionPrefix"]}{ex.Message}", ex, "System", category: LogCategory.Security);
            return Fail($"{LanguageManager.Instance["LIV_LoginFailedExceptionPrefix"]}{ex.Message}");
        }
    }

    /// <inheritdoc/>
    public async Task CancelQrLoginAsync(string payload, CancellationToken cancellationToken = default)
    {
        IServerGateway? gateway = GetGateway();
        if (gateway is null)
        {
            return;
        }

        await gateway.CancelQrLoginAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        string? leavingName = _sysSharedResources.NowLoginUser?.UserName;
        CancelSession();
        _serverUserId = null;
        // 审计必须在清空身份之前：此时 IsTemporary 仍能真实反映“是否临时会话注销”。
        Audit(OperationAction.Logout, leavingName ?? string.Empty, "用户注销");
        // 置空触发 LogOut 事件与权限清零；对 null 不写库（既有语义）。
        _sysSharedResources.NowLoginUser = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public IObservable<bool> ObserveSingleLoginAvailable()
    {
        IServerGateway? gateway = GetGateway();
        if (gateway is null)
        {
            // 无网关实现（ST-11 未注册）：直接给出不为真的初始流（对照 PermissionService 的 StartWith 范式）。
            return new Signal<bool>().StartWith(false);
        }
        return gateway.ObserveState()
            .Select(_ => gateway.IsSingleLoginAvailable)
            .StartWith(gateway.IsSingleLoginAvailable);
    }

    private void OnSessionExpired()
    {
        string? leavingName = _sysSharedResources.NowLoginUser?.UserName;
        // 到期自动注销：取消会话、恢复默认无权限，再通知 UI。
        CancelSession();
        _serverUserId = null;
        Audit(OperationAction.Logout, leavingName ?? string.Empty, "单次密钥到期自动注销");
        _sysSharedResources.NowLoginUser = null;
        TemporarySessionExpired?.Invoke();
    }

    private void CancelSession()
    {
        SingleLoginSession? session = Interlocked.Exchange(ref _session, null);
        if (session is not null)
        {
            session.Expired -= OnSessionExpired;
            session.Cancel();
            session.Dispose();
        }
    }

    /// <summary>
    /// 服务器登录成功后的身份登记：记住平台用户主键并挂上 <c>UserSessionRevoked</c> 订阅（只挂一次）。
    /// 推送只是提示：命中本会话归属即登出；未命中忽略（残余访问令牌由服务端 epoch 守卫兜底）。
    /// </summary>
    private void AdoptServerIdentity(IServerGateway gateway, Guid serverUserId)
    {
        _serverUserId = serverUserId;
        if (!ReferenceEquals(_revokedHookedGateway, gateway))
        {
            if (_revokedHookedGateway is not null)
            {
                _revokedHookedGateway.UserSessionRevokedReceived -= OnUserSessionRevoked;
            }

            gateway.UserSessionRevokedReceived += OnUserSessionRevoked;
            _revokedHookedGateway = gateway;
        }
    }

    private void OnUserSessionRevoked(UserSessionRevokedCommand cmd)
    {
        if (_serverUserId is not Guid uid || uid != cmd.UserId)
        {
            return;
        }

        string? leavingName = _sysSharedResources.NowLoginUser?.UserName;
        _serverUserId = null;
        // 回调在 SignalR 后台线程：对照 OnSessionExpired 既有做法直接清态（NowLoginUser 置空触发 UI 回登录页）。
        CancelSession();
        Audit(OperationAction.Logout, leavingName ?? string.Empty, $"服务器吊销会话（原因：{cmd.Reason}），本地自动登出");
        _sysSharedResources.NowLoginUser = null;
        TemporarySessionExpired?.Invoke();
    }

    /// <summary>
    /// 在线兜底：本地用户名密码未命中时用服务器账号登录。成功只做内存态登录，
    /// 不写本地用户表/登录设置（服务器用户在本机库里没有对应行，重启后无从恢复）。
    /// 与单次密钥不同，此路径没有到期会话托管，须参与自动退出倒计时，否则账户会一直在线。
    /// </summary>
    private async Task<LoginOutcome?> TryServerLoginAsync(string userName, string password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
        {
            return null;
        }

        IServerGateway? gateway = GetGateway();
        if (gateway is null || !gateway.IsOnline)
        {
            return null;
        }

        SingleLoginSessionInfo? session = await gateway
            .SignInWithPasswordAsync(userName, password, cancellationToken)
            .ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        SysUserDto serverUser = BuildServerUser(session);
        CancelSession();
        _sysSharedResources.ApplyEphemeralLogin(serverUser, participateAutoQuit: true);
        AdoptServerIdentity(gateway, session.UserId);
        Audit(OperationAction.Login, serverUser.UserName, "登录（服务器账号）");
        return new LoginOutcome(true, null, false, null);
    }

    /// <summary>
    /// 把服务器会话（单次密钥签发人、扫码审批人或口令登录用户）翻译成本地登录身份。
    /// 角色名与权限全部来自服务器，不再套用本地工程师基线：服务器收回权限后下次登录立即生效。
    /// </summary>
    private static SysUserDto BuildServerUser(SingleLoginSessionInfo session)
    {
        IReadOnlyList<PermissionType> permissions = ClientPermissionMapper.ToPermissionTypes(session.Permissions);

        string userName = !string.IsNullOrWhiteSpace(session.DisplayName)
            ? session.DisplayName!
            : !string.IsNullOrWhiteSpace(session.UserName) ? session.UserName : "服务器用户";
        string roleName = session.RoleNames.Count > 0
            ? string.Join("、", session.RoleNames)
            : "服务器用户";

        return new SysUserDto
        {
            SysUserId = session.UserId,
            UserName = userName,
            IsEnable = true,
            SysRole = new SysRole
            {
                SysRoleId = Guid.NewGuid(),
                RoleName = roleName,
                RoleDescription = "来自服务器账号的角色与权限",
                RolePermissions = [.. permissions],
            },
        };
    }

    private IServerGateway? GetGateway()
    {
        // 网关（ST-11）可能尚未注册：容错解析，缺失即视为离线，不影响既有用户名密码登录。
        try
        {
            return _serviceProvider.GetService(typeof(IServerGateway)) as IServerGateway;
        }
        catch
        {
            return null;
        }
    }

    private static string SingleLoginText(string key, string fallback)
    {
        string text = LanguageManager.Instance[key];
        return string.IsNullOrEmpty(text) ? fallback : text;
    }

    private static LoginOutcome Fail(string message) => new(false, message, false, null);

    /// <summary>
    /// ST-15 审计埋点：容错解析 <see cref="IOperationLogService"/>（未注册/退出期为 null 即静默跳过），
    /// 任何异常都不外抛——审计是旁路能力，绝不能影响登录/注销主流程。
    /// </summary>
    private void Audit(OperationAction action, string target, string? detail = null, bool success = true, string? error = null)
    {
        try
        {
            (_serviceProvider.GetService(typeof(IOperationLogService)) as IOperationLogService)?.LogAction(action, target, detail, success, error);
        }
        catch
        {
            // 审计失败静默
        }
    }

    public void Dispose()
    {
        if (_revokedHookedGateway is not null)
        {
            _revokedHookedGateway.UserSessionRevokedReceived -= OnUserSessionRevoked;
            _revokedHookedGateway = null;
        }

        CancelSession();
    }
}
