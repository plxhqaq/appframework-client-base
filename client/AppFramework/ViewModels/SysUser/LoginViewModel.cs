using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Utils;
using AppFramework.Entity.SysUserManage.Dto;
using AppFramework.Service.Login;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    /// <summary>
    /// 登录页视图模型：瘦身为纯表现层编排，登录/无密码/单次密钥的实际逻辑委托 <see cref="ILoginService"/>。
    /// 用户名密码/无密码流程的行为（错误文案、记住用户、IsLoginSuccess 触发关窗）与重构前一致。
    /// </summary>
    public class LoginViewModel : ViewModelBase, IDisposable
    {
        private readonly ILoginService _loginService;
        private IDisposable? _availabilitySubscription;
        private DispatcherTimer? _countdownTimer;

        // 扫码登录：进页起码 + 10 分钟展示倒计时（服务端时钟为准，此处仅展示/到期置遮罩），后台等待审批。
        private const int QrExpireMinutes = 10;
        private DispatcherTimer? _qrTimer;
        private CancellationTokenSource? _qrCts;
        private DateTime _qrDeadlineUtc;
        // 当前二维码载荷（含服务端会话 id）：停码时据此注销待审批会话，避免管理台留下幽灵单。
        private string? _qrPayload;

        #region 属性
        private string _errorMessage = "";
        public string ErrorMessage
        {
            get => _errorMessage;
            set => this.RaiseAndSetIfChanged(ref _errorMessage, value);
        }

        private bool _hasError = false;
        public bool HasError
        {
            get => _hasError;
            set => this.RaiseAndSetIfChanged(ref _hasError, value);
        }

        private bool _isLoginSuccess = false;
        public bool IsLoginSuccess
        {
            get => _isLoginSuccess;
            set => this.RaiseAndSetIfChanged(ref _isLoginSuccess, value);
        }

        private bool _isRememberUser = false;
        public bool IsRememberUser
        {
            get => _isRememberUser;
            set => this.RaiseAndSetIfChanged(ref _isRememberUser, value);
        }

        private bool _isShowNoPasswordUsers = false;
        public bool IsShowNoPasswordUsers
        {
            get => _isShowNoPasswordUsers;
            set => this.RaiseAndSetIfChanged(ref _isShowNoPasswordUsers, value);
        }

        private ObservableCollection<SysUserDto> _noPasswordUsers = [];
        public ObservableCollection<SysUserDto> NoPasswordUsers
        {
            get => _noPasswordUsers;
            set => this.RaiseAndSetIfChanged(ref _noPasswordUsers, value);
        }

        private SysUserDto? _selectedNoPasswordUser;
        public SysUserDto? SelectedNoPasswordUser
        {
            get => _selectedNoPasswordUser;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedNoPasswordUser, value);
                if (value != null)
                {
                    IsShowNoPasswordUsers = false;
                    // F12-①：真异步登录，避免在 UI 线程属性变更器内 sync-over-async
                    _ = ExecuteLoginAsync(value.UserName, "", true);
                }
            }
        }

        // ===== 单次密钥登录（S8/C3）=====
        private string _singleKeyInput = "";
        public string SingleKeyInput
        {
            get => _singleKeyInput;
            set => this.RaiseAndSetIfChanged(ref _singleKeyInput, value);
        }

        private bool _isSingleLoginVisible = false;
        /// <summary>单次密钥区是否可见（仅服务器在线时显示；离线自动隐藏，S8/C3）。</summary>
        public bool IsSingleLoginVisible
        {
            get => _isSingleLoginVisible;
            set => this.RaiseAndSetIfChanged(ref _isSingleLoginVisible, value);
        }

        private string _singleKeyRemainingText = "";
        /// <summary>临时会话剩余时间展示文本。</summary>
        public string SingleKeyRemainingText
        {
            get => _singleKeyRemainingText;
            set => this.RaiseAndSetIfChanged(ref _singleKeyRemainingText, value);
        }

        private bool _isShowSingleKeyDrawer = false;
        /// <summary>单次密钥抽屉是否打开（仅由"单次密钥登录"入口按钮驱动，S8/C3）。</summary>
        public bool IsShowSingleKeyDrawer
        {
            get => _isShowSingleKeyDrawer;
            set => this.RaiseAndSetIfChanged(ref _isShowSingleKeyDrawer, value);
        }

        // ===== 扫码登录（触摸屏无键盘设备）=====
        private BitmapSource? _qrImage;
        /// <summary>当前二维码位图（进扫码页签时由载荷生成；离线/过期清图由遮罩覆盖）。</summary>
        public BitmapSource? QrImage
        {
            get => _qrImage;
            set => this.RaiseAndSetIfChanged(ref _qrImage, value);
        }

        private string _qrRemainingText = "";
        /// <summary>二维码下方剩余时间/状态文本。</summary>
        public string QrRemainingText
        {
            get => _qrRemainingText;
            set => this.RaiseAndSetIfChanged(ref _qrRemainingText, value);
        }

        private bool _isQrExpired;
        /// <summary>二维码是否已过期（控制过期遮罩 + 刷新按钮显隐）。</summary>
        public bool IsQrExpired
        {
            get => _isQrExpired;
            set => this.RaiseAndSetIfChanged(ref _isQrExpired, value);
        }
        #endregion

        #region 命令
        public ReactiveCommand<RxVoid, RxVoid> NoPasswordLoginCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> SingleKeyEntryCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> SingleKeyLoginCommand { get; }
        /// <summary>刷新二维码命令（过期遮罩上的刷新按钮；重新发起一次扫码登录）。</summary>
        public ReactiveCommand<RxVoid, RxVoid> QrRefreshCommand { get; }
        #endregion

        public LoginViewModel(ILoginService loginService)
        {
            _loginService = loginService;
            // F12-①：无密码登录改真异步（CreateFromTask），不在 UI 线程 sync-over-async。
            NoPasswordLoginCommand = ReactiveCommand.CreateFromTask(NoPasswordLoginAsync);
            SingleKeyEntryCommand = ReactiveCommand.Create(OpenSingleKeyDrawer);
            // 单次密钥登录走真异步（不再在 UI 线程 sync-over-async），规避网关兑换令牌的 SynchronizationContext 死锁。
            SingleKeyLoginCommand = ReactiveCommand.CreateFromTask(SingleKeyLoginAsync);
            // 刷新二维码：重新发起一次扫码登录（重新生成请求码与二维码）。
            QrRefreshCommand = ReactiveCommand.CreateFromTask(async () => await StartQrLoginCoreAsync());

            // 平台 REST 已配置即显示单次密钥区（与设备 Hub 在线状态无关）；无网关实现时恒为 false（不影响用户名密码登录）。
            _availabilitySubscription = _loginService.ObserveSingleLoginAvailable()
                .Subscribe(visible => ExecuteOnUIThread(() => IsSingleLoginVisible = visible));

            // 临时会话到期：刷新倒计时文本（自动注销逻辑在服务内完成）。
            _loginService.TemporarySessionExpired += OnTemporarySessionExpired;
        }

        private void OnTemporarySessionExpired()
        {
            ExecuteOnUIThread(() =>
            {
                StopCountdown();
                SingleKeyRemainingText = "";
            });
        }

        /// <summary>
        /// 提交模式的登录方法，接受用户名和密码参数（委托 ILoginService，行为对照重构前 ExecuteLogin）。
        /// F12-①：改真异步，登录等待期间不阻塞 UI 线程（规避 LoginAsync 内部的 SynchronizationContext 死锁）。
        /// </summary>
        public async Task ExecuteLoginAsync(string userName, string password, bool ignoreSettings = false)
        {
            try
            {
                LoginOutcome outcome = await _loginService.LoginAsync(userName, password, ignoreSettings, IsRememberUser)
                    .ConfigureAwait(false);
                await RunOnUiThreadAsync(() =>
                {
                    if (outcome.Success)
                    {
                        HasError = false;
                        ErrorMessage = "";
                        // 与重构前一致：置真触发关窗（下方 finally 复位，绑定同步捕获到真值）
                        IsLoginSuccess = true;
                    }
                    else
                    {
                        HasError = true;
                        ErrorMessage = outcome.Message ?? "";
                    }
                });
            }
            catch (Exception ex)
            {
                await RunOnUiThreadAsync(() =>
                {
                    HasError = true;
                    ErrorMessage = $"{LanguageManager.Instance["LIV_LoginFailedExceptionPrefix"]}{ex.Message}";
                });
            }
            finally
            {
                await RunOnUiThreadAsync(() => IsLoginSuccess = false);
            }
        }

        private async Task NoPasswordLoginAsync()
        {
            try
            {
                NoPasswordLoginResult users = await _loginService.QueryNoPasswordUsersAsync()
                    .ConfigureAwait(false);
                await RunOnUiThreadAsync(() =>
                {
                    if (users.Success)
                    {
                        if (users.Users.Count <= 0)
                        {
                            HasError = true;
                            ErrorMessage = LanguageManager.Instance["LIV_NoPasswordUsersNotFoundError"];
                        }
                        else if (users.Users.Count == 1)
                        {
                            // 只有一个无密码用户，留待下方统一异步登录
                        }
                        else
                        {
                            // 找到多个无密码用户
                            NoPasswordUsers = new ObservableCollection<SysUserDto>(users.Users);
                            IsShowNoPasswordUsers = true;
                        }
                    }
                    else
                    {
                        HasError = true;
                        ErrorMessage = users.Message ?? LanguageManager.Instance["LIV_DatabaseConnectionFailedText"];
                    }
                });

                // 单用户直接登录（真异步，await 已在 UI 上下文之外完成查询）
                if (users.Success && users.Users.Count == 1)
                {
                    await ExecuteLoginAsync(users.Users[0].UserName, "", true);
                }
            }
            catch (Exception ex)
            {
                await RunOnUiThreadAsync(() =>
                {
                    HasError = true;
                    ErrorMessage = $"{LanguageManager.Instance["LIV_NoPasswordLoginExceptionPrefix"]}{ex.Message}";
                });
            }
            finally
            {
                await RunOnUiThreadAsync(() => IsLoginSuccess = false);
            }
        }

        /// <summary>
        /// 将状态变更操作编组回 UI 线程执行（ReactiveCommand.CreateFromTask 的续接与属性绑定需在 UI 线程）。
        /// </summary>
        private static Task RunOnUiThreadAsync(Action action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                action();
                return Task.CompletedTask;
            }
            return dispatcher.InvokeAsync(action).Task;
        }

        /// <summary>入口按钮：复位错误与输入后打开密钥抽屉（与无密码抽屉同为侧边弹层）。</summary>
        private void OpenSingleKeyDrawer()
        {
            SingleKeyInput = "";
            HasError = false;
            ErrorMessage = "";
            // 密钥会话是一次性临时身份，与「下次自动登录」无关；不勾选住复选框，
            // 避开操作员误以为密钥登录会被记住（也不会因此错误地清除已记住的常规用户）。
            IsRememberUser = false;
            IsShowSingleKeyDrawer = true;
        }

        private async Task SingleKeyLoginAsync()
        {
            try
            {
                LoginOutcome outcome = await _loginService.LoginWithSingleKeyAsync(SingleKeyInput);
                // 结果应用整段必须在 UI 线程：LoginWithSingleKeyAsync 内部 ConfigureAwait(false)，续接落在线程池上。
                // 两处硬依赖：① StartCountdown 要建 DispatcherTimer（非 UI 线程建的定时器挂在没有消息泵 Dispatcher 上，
                // 倒计时永不 tick）；② IsLoginSuccess 要能被 CheckLoginState.IsEnabled 同步收到（见下方注释）。
                await RunOnUiThreadAsync(() =>
                {
                    if (outcome.Success)
                    {
                        HasError = false;
                        ErrorMessage = "";
                        StartCountdown();
                        IsShowSingleKeyDrawer = false;
                        // 置真触发关窗：绑定同步推动 CheckLoginState.IsEnabled→Close。
                        // 不可再紧跟一句「= false」复位：本段若在后台线程执行时 WPF 绑定是异步 marshal 的，
                        // 真值会被随后的 false 合并吞掉，导致窗口不关；复位交给下方 finally。
                        IsLoginSuccess = true;
                    }
                    else
                    {
                        HasError = true;
                        ErrorMessage = outcome.Message ?? "";
                    }
                });
            }
            catch (Exception ex)
            {
                await RunOnUiThreadAsync(() =>
                {
                    HasError = true;
                    ErrorMessage = $"{LanguageManager.Instance["LIV_LoginFailedExceptionPrefix"]}{ex.Message}";
                });
            }
            finally
            {
                // 与 ExecuteLoginAsync 同构：Close() 已在上面同步执行完，这里只清理瞬态标志。
                // 若上面已触发导航异常（outcome 为 Fail），这句也会随之抛出并被 catch 兜住，
                // 错误文案仍能显示在登录页（保持原有的失败可见行为）。
                await RunOnUiThreadAsync(() => IsLoginSuccess = false);
            }
        }

        private void StartCountdown()
        {
            _countdownTimer?.Stop();
            _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _countdownTimer.Tick += (_, _) => UpdateCountdownText();
            _countdownTimer.Start();
            UpdateCountdownText();
        }

        private void UpdateCountdownText()
        {
            TimeSpan? remaining = _loginService.TemporaryRemaining;
            if (remaining is null || remaining.Value <= TimeSpan.Zero)
            {
                SingleKeyRemainingText = "";
                StopCountdown();
                return;
            }
            SingleKeyRemainingText = $"{(int)remaining.Value.TotalHours:00}:{remaining.Value.Minutes:00}:{remaining.Value.Seconds:00}";
        }

        private void StopCountdown()
        {
            _countdownTimer?.Stop();
            _countdownTimer = null;
        }

        // ===== 扫码登录编排 =====

        /// <summary>进入扫码页签/点刷新时调用：立刻起码并后台等待审批（fire-and-forget，状态经属性回投 UI）。</summary>
        public void StartQrLogin()
        {
            _ = StartQrLoginCoreAsync();
        }

        private async Task StartQrLoginCoreAsync()
        {
            StopQr();
            await RunOnUiThreadAsync(() =>
            {
                HasError = false;
                ErrorMessage = "";
                IsQrExpired = false;
                QrImage = null;
                QrRemainingText = "";
            });

            string? payload;
            try
            {
                payload = await _loginService.StartQrLoginAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 身份主标识缺失等可修复问题要原样提示，不能只显示“扫码不可用”。
                await RunOnUiThreadAsync(() =>
                {
                    HasError = true;
                    ErrorMessage = ex.Message;
                    IsQrExpired = true;
                    QrRemainingText = ex.Message;
                });
                return;
            }

            if (payload is null)
            {
                // 未连服务器/登记失败：以过期遮罩形态呈现不可用文案（仍可点刷新重试）。
                await RunOnUiThreadAsync(() =>
                {
                    IsQrExpired = true;
                    QrRemainingText = LanguageManager.Instance["LIV_QrLoginUnavailableText"];
                });
                return;
            }

            BitmapSource image = QRCodeHelper.Generate(payload, 240, 240);
            _qrDeadlineUtc = DateTime.UtcNow.AddMinutes(QrExpireMinutes);
            _qrPayload = payload;
            _qrCts = new CancellationTokenSource();
            CancellationToken ct = _qrCts.Token;

            await RunOnUiThreadAsync(() =>
            {
                QrImage = image;
                IsQrExpired = false;
                UpdateQrCountdown();
                StartQrTimer();
            });

            _ = WaitForQrApprovalAsync(payload, ct);
        }

        private async Task WaitForQrApprovalAsync(string payload, CancellationToken ct)
        {
            try
            {
                LoginOutcome outcome = await _loginService.WaitForQrLoginAsync(payload, QrExpireMinutes * 60, ct).ConfigureAwait(false);
                // 已被刷新/离页取消：不再改动 UI（新一次扫码已接管）。
                if (ct.IsCancellationRequested)
                {
                    return;
                }
                await RunOnUiThreadAsync(() =>
                {
                    if (outcome.Success)
                    {
                        HasError = false;
                        ErrorMessage = "";
                        // 已批准：会话已有结论，停码不必再通知服务端取消。
                        _qrPayload = null;
                        StopQr();
                        // 与单次密钥同构：临时工程师会话，置真触发关窗（绑定→CheckLoginState.IsEnabled→Close）。
                        // 复位不在这里做：一句「= false」紧跟在后面时，若本段跑在后台线程，WPF 绑定会异步
                        // marshal 而把真值合并掉，关窗信号丢失；改由下方 finally 统一复位（与 ExecuteLoginAsync 同构）。
                        IsLoginSuccess = true;
                    }
                    else
                    {
                        // 超时/失败：落回过期遮罩，提示可刷新。
                        IsQrExpired = true;
                        QrRemainingText = outcome.Message ?? LanguageManager.Instance["LIV_QrExpiredText"];
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // 主动刷新/离页取消：忽略。
            }
            catch (Exception ex)
            {
                await RunOnUiThreadAsync(() =>
                {
                    IsQrExpired = true;
                    QrRemainingText = ex.Message;
                });
            }
            finally
            {
                // 置真已同步推动 Close，这里只清理瞬态标志；本方法为 fire-and-forget，
                // 不再往上抛（取消/离页路径下 VM 随后就随窗体 Dispose）。
                try
                {
                    await RunOnUiThreadAsync(() => IsLoginSuccess = false);
                }
                catch
                {
                    // 复位失败不影响已关窗的登录结果
                }
            }
        }

        private void StartQrTimer()
        {
            _qrTimer?.Stop();
            _qrTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _qrTimer.Tick += (_, _) => UpdateQrCountdown();
            _qrTimer.Start();
        }

        private void UpdateQrCountdown()
        {
            TimeSpan remaining = _qrDeadlineUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                QrRemainingText = "";
                if (!IsQrExpired)
                {
                    // 到点先置遮罩（等待任务亦会同时超时，不重复改动）。
                    IsQrExpired = true;
                }
                _qrTimer?.Stop();
                return;
            }
            QrRemainingText = $"{LanguageManager.Instance["LIV_QrRemainingPrefix"]}{remaining.ToString(@"mm\:ss")}";
        }

        /// <summary>停码：离开扫码页签/关窗/刷新前调用，停表、取消等待，并注销服务端待审批会话。</summary>
        public void StopQr()
        {
            _qrTimer?.Stop();
            _qrTimer = null;
            try
            {
                _qrCts?.Cancel();
            }
            catch
            {
                // 取消失败忽略（等待任务自行结束）
            }
            _qrCts?.Dispose();
            _qrCts = null;

            string? payload = Interlocked.Exchange(ref _qrPayload, null);
            if (payload is not null)
            {
                // 停码即注销：否则离开页面后管理台仍挂着一张能反复审批、但对客户端毫无作用的幽灵单。
                _ = _loginService.CancelQrLoginAsync(payload, CancellationToken.None);
            }
        }

        /// <summary>释放订阅：LoginView 关闭时调用，避免 transient VM 在单例服务上累积事件处理。</summary>
        public void Dispose()
        {
            _loginService.TemporarySessionExpired -= OnTemporarySessionExpired;
            _availabilitySubscription?.Dispose();
            _availabilitySubscription = null;
            StopCountdown();
            StopQr();
        }
    }
}
