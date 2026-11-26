using System.Timers;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using ReactiveUI;
using Timer = System.Timers.Timer;

namespace AppFramework.Core.Share.Model
{
    public class SysSharedResources : ViewModelBase
    {
        private readonly ISysUserService _sysUserService;
        private SysUserDto? _nowLoginUser;

        /// <summary>
        /// 当前生效的临时（单次密钥）身份；null 表示没有临时会话。
        /// 只用于识别「这个用户库里没有对应行」，不参与任何持久化。
        /// </summary>
        private SysUserDto? _ephemeralUser;
        private readonly Timer _quitTimer;
        private int _quitTimerRunCount;
        private SysLoginSettingDto _nowSysLoginSetting = new();

        public delegate void LoginUserChangedEventHandler(SysUserDto? sysUserDto, LoginChangedType changedType);
        public event LoginUserChangedEventHandler? LoginUserChanged;

        private void StartQuitTimer()
        {
            if (_quitTimerRunCount != 0)
                _quitTimerRunCount = 1;
            else
                _quitTimer.Start();
        }

        private void StopQuitTimer()
        {
            if (_quitTimerRunCount != 0)
            {
                _quitTimer.Stop();
                _quitTimerRunCount = 0;
            }
        }

        /// <summary>
        /// 当前账户是否处于自动退出倒计时：自动退出计时器在走即为真（临时会话/已是退出用户不算）。
        /// </summary>
        public bool IsQuitCountdownActive => _quitTimer.Enabled;

        /// <summary>
        /// 距当前账户自动退出的剩余秒数；无倒计时（未启用/不在计时）返回 null。
        /// 与 QuitTimer_Elapsed 同一口径：阈值取 Max(AutoQuitSeconds, 60)，减去已 tick 秒数。
        /// </summary>
        public int? QuitCountdownSeconds
        {
            get
            {
                if (!_quitTimer.Enabled)
                {
                    return null;
                }

                int total = Math.Max(NowSysLoginSetting.AutoQuitSeconds, 60);
                int remaining = total - _quitTimerRunCount;
                return remaining > 0 ? remaining : null;
            }
        }

        public SysUserDto? NowLoginUser
        {
            get => _nowLoginUser;
            set
            {

                if (_nowLoginUser is not null && _nowLoginUser.Equals(value))
                {
                    return;
                }
                // 临时（单次密钥）身份的重新赋值一律走旁路：用户管理/头像/个人信息等保存后会回写
                // NowLoginUser，若按常规分支处理就会把库里不存在的临时用户当正常用户写表、并重新起
                // 自动退出计时，等于把本次密钥会话「记住」了。
                if (value is not null && _ephemeralUser is not null && _ephemeralUser.SysUserId == value.SysUserId)
                {
                    ApplyEphemeralLogin(value);
                    return;
                }
                // 切到真实用户或登出：临时身份标记失效
                _ephemeralUser = null;
                LoginChangedType changedType;
                if (_nowLoginUser is null && value is not null)
                {
                    // 登录
                    changedType = LoginChangedType.LogIn;
                }
                else if (_nowLoginUser is not null && value is null)
                {
                    // 退出登录
                    changedType = LoginChangedType.LogOut;
                }
                else if (_nowLoginUser is not null && value is not null)
                {
                    if (_nowLoginUser.SysUserId.Equals(value.SysUserId))
                    {
                        // 无变化
                        changedType = LoginChangedType.None;
                    }
                    else
                    {
                        // 切换用户
                        changedType = LoginChangedType.LogSwitch;
                    }
                }
                else
                {
                    // 无变化
                    changedType = LoginChangedType.None;
                }
                _nowLoginUser = value;
                // 自动退出登录
                if (_nowLoginUser != null)
                {
                    // 更新登录次数和最后登录时间
                    _nowLoginUser.LoginTimes++;
                    _nowLoginUser.LastLoginTime = DateTime.Now;
                    var result = _sysUserService.UpdateSysUsers([_nowLoginUser]);
                    if (!result.IsSuccess)
                    {
                        AppLogger.Error(LanguageManager.Instance["SSR_UpdateUserInfoFailedLogPrefix"] + result.Message, result.Exception, category: LogCategory.Security);
                    }
                    // 自动退出登录判断
                    SysUserDto sysUserDto = NowSysLoginSetting.QuitUser ?? NowSysLoginSetting.DefaultUser;
                    if (_nowLoginUser.Equals(sysUserDto))
                    {
                        StopQuitTimer();
                    }
                    else
                    {
                        if (NowSysLoginSetting.IsAutoQuit)
                        {
                            StartQuitTimer();
                        }
                    }
                }
                else
                {
                    StopQuitTimer();
                }
                // 登录状态改变事件触发
                LoginUserChanged?.Invoke(_nowLoginUser, changedType);
            }
        }

        /// <summary>
        /// 当前登录身份是否为单次密钥临时会话（仅内存态、库中无对应行）。供操作日志（ST-15）标注审计来源，
        /// 与 <see cref="ApplyEphemeralLogin"/> 的旁路赋值同生命周期：临时会话置位、切真实用户/登出即清。
        /// </summary>
        public bool IsEphemeralLogin => _ephemeralUser is not null && ReferenceEquals(_ephemeralUser, _nowLoginUser);

        /// <summary>
        /// 设置临时（仅内存态）登录用户：仅驱动登录变化事件与权限重算，
        /// 不写本地用户表、不写登录设置（含「记住用户」）。供单次密钥/扫码/服务器账号登录使用，
        /// 避免污染客户端用户库；服务器身份在本机库里没有对应行，因此重启后无从恢复（会话只随进程存在）。
        /// <paramref name="participateAutoQuit"/> 为真时按 <see cref="IsAutoQuit"/> 起自动退出倒计时
        /// （服务器账号口令兜底登录用：无到期会话托管，不起计时就会一直在线）；
        /// 为假（默认）时停掉倒计时，由 SingleLoginSession 自行控制到期登出。
        /// 不改变 <see cref="NowLoginUser"/> 既有语义，仅为旁路。</summary>
        public void ApplyEphemeralLogin(SysUserDto user, bool participateAutoQuit = false)
        {
            ArgumentNullException.ThrowIfNull(user);
            SysUserDto? previous = _nowLoginUser;
            LoginChangedType changedType;
            if (previous is null)
            {
                changedType = LoginChangedType.LogIn;
            }
            else if (previous.SysUserId.Equals(user.SysUserId))
            {
                changedType = LoginChangedType.None;
            }
            else
            {
                changedType = LoginChangedType.LogSwitch;
            }
            _nowLoginUser = user;
            _ephemeralUser = user;
            if (participateAutoQuit)
            {
                // 服务器账号登录没有到期会话托管，和真实用户同口径参与自动退出，否则不手动退出会一直在线
                if (NowSysLoginSetting.IsAutoQuit)
                {
                    StartQuitTimer();
                }
            }
            else
            {
                // 单次密钥/扫码会话不走自动退出计时（由 SingleLoginSession 自行控制到期登出）
                StopQuitTimer();
            }
            LoginUserChanged?.Invoke(_nowLoginUser, changedType);
        }

        public SysLoginSettingDto NowSysLoginSetting
        {
            get => _nowSysLoginSetting;
            set
            {
                this.RaiseAndSetIfChanged(ref _nowSysLoginSetting, value);
                var temp = _sysUserService.UpdateSysLoginSetting(_nowSysLoginSetting);
                if (!temp.IsSuccess)
                {
                    AppLogger.Error(LanguageManager.Instance["SSR_UpdateSysLoginSettingFailedLogPrefix"] + temp.Message, temp.Exception, category: LogCategory.Security);
                }
            }
        }

        public SysSharedResources(ISysUserService sysUserService)
        {
            _sysUserService = sysUserService;
            _quitTimer = new Timer(1000);
            _quitTimer.Elapsed += QuitTimer_Elapsed;
            Initialize();
        }

        private void QuitTimer_Elapsed(object? sender, ElapsedEventArgs e)
        {
            _quitTimerRunCount++;
            if (_quitTimerRunCount >= Math.Max(NowSysLoginSetting.AutoQuitSeconds, 60))
            {
                _quitTimer.Stop();
                _quitTimerRunCount = 0;
                try
                {
                    if (NowSysLoginSetting.IsAutoQuit)
                    {
                        SysUserDto quitUser = NowSysLoginSetting.QuitUser ?? NowSysLoginSetting.DefaultUser;
                        // 检查退出用户是否为无密码用户
                        var result = _sysUserService.QueryNoPasswordSysUsers();
                        if (result.IsSuccess)
                        {
                            if (!result.Data.Contains(quitUser))
                            {
                                // 设置退出用户为操作员
                                quitUser = result.Data.Find(x => x.UserName.Equals(SysAutoCreatedManager.OperatorUserName)) ?? NowSysLoginSetting.DefaultUser;
                                NowSysLoginSetting.QuitUser = quitUser;
                                _sysUserService.UpdateSysLoginSetting(NowSysLoginSetting);
                            }
                        }
                        NowLoginUser = quitUser;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error(LanguageManager.Instance["LOG_ScheduledLogoutEx"], ex, "System", category: LogCategory.Security);
                }
            }
        }

        private void Initialize()
        {
            // 启动时读取一次登录设置
            RefreshSysLoginSetting();
            if (NowSysLoginSetting.RememberUser is not null)
            {
                // 有记住用户，则检查记住用户有效期
                if (NowSysLoginSetting.RememberUserDays >= 0)
                {
                    if (NowSysLoginSetting.RememberUser.LastLoginTime > DateTime.Now.AddDays(-NowSysLoginSetting.RememberUserDays))
                    {
                        NowLoginUser = NowSysLoginSetting.RememberUser;
                    }
                    else
                    {
                        NowSysLoginSetting.RememberUser = null;
                        if (NowSysLoginSetting.AutoLoginDefaultUser)
                        {
                            // 有效期过期，尝试使用默认用户登录
                            NowLoginUser = NowSysLoginSetting.DefaultUser;
                        }
                        else
                        {
                            // 不自动登录
                            NowLoginUser = null;
                        }
                        var temp = _sysUserService.UpdateSysLoginSetting(NowSysLoginSetting);
                        if (!temp.IsSuccess)
                        {
                            AppLogger.Error(LanguageManager.Instance["SSR_UpdateSysLoginSettingFailedLogPrefix"] + temp.Message, temp.Exception, category: LogCategory.Security);
                        }
                    }
                }
                else
                {
                    NowLoginUser = NowSysLoginSetting.RememberUser;
                }
            }
            else
            {
                if (NowSysLoginSetting.AutoLoginDefaultUser)
                {
                    // 没有记住用户，尝试使用默认用户登录
                    NowLoginUser = NowSysLoginSetting.DefaultUser;
                }
                else
                {
                    // 不使用默认用户，不自动登录
                    NowLoginUser = null;
                }
            }
        }

        public void RefreshSysLoginSetting()
        {
            var result = _sysUserService.QuerySysLoginSetting();
            if (result.IsSuccess)
            {
                _nowSysLoginSetting = result.Data;
            }
            else
            {
                AppLogger.Error(LanguageManager.Instance["SSR_InitSysLoginSettingFailedLogPrefix"] + result.Message, result.Exception, category: LogCategory.Security);
            }
        }
    }
}
