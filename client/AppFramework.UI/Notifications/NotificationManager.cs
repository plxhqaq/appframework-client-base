using System.Windows;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.UI.Controls;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 通用提示框架的统一门面（静态）。把散落的 <see cref="AppMessage"/>（轻快提示）与
    /// <see cref="AlarmCenter"/>（右下角卡片）纳入同一入口，并新增居中弹窗、权限解锁弹窗、崩溃弹窗三类能力。
    ///
    /// 设计取向：门面只做"分发与线程编组"，不新造轮子 —— 轻快提示转发 <see cref="AppMessage"/>、
    /// 卡片转发 <see cref="AlarmCenter"/>、崩溃转发 <see cref="ProgramCrashTip"/>、居中提示走
    /// <see cref="CenteredNoticeWindow"/>、权限解锁走独立的 <see cref="PermissionUnlockWindow"/>。既有数百调用点不必改动（<see cref="AppMessage"/> 签名保持不变）。
    ///
    /// 【层级约定】与 <see cref="AppMessage"/> 同为表现层设施，只供 ViewModel / 页面 / 组合根调用；
    /// 跨层上报（如权限校验）经 <see cref="UnlockValidator"/> 委托由 App.xaml.cs 注入，本层不反向依赖 Service/Module。
    /// </summary>
    public static class NotificationManager
    {
        /// <summary>
        /// 权限解锁校验委托：传入用户名/密码，返回该用户是否"密码正确且拥有解锁弹窗权限"。
        /// 由 App.xaml.cs 组合根装配；未装配时权限弹窗降级为普通居中确认并告警，绝不因未接线而卡死或放行。
        /// </summary>
        public static Func<string, string, bool>? UnlockValidator { get; set; }

        /// <summary>
        /// 单次登录密钥/扫码解锁可用性委托：返回平台 REST 是否已配置（可尝试密钥/扫码解锁）。由 App.xaml.cs 组合根装配；
        /// 未装配或返回 false 时，<see cref="Controls.PermissionUnlockWindow"/> 隐藏密钥解锁区。
        /// </summary>
        public static Func<bool>? SingleKeyUnlockAvailable { get; set; }

        /// <summary>
        /// 单次登录密钥解锁校验委托：传入 6 位密钥，向服务器兑换校验、仅返回是否授权成功（不切换当前登录身份）。
        /// 由 App.xaml.cs 组合根桥接 <c>IServerGateway.RedeemSingleLoginKeyAsync</c>；未装配时密钥解锁不生效。
        /// </summary>
        public static Func<string, Task<bool>>? SingleKeyUnlockAsync { get; set; }

        /// <summary>
        /// 扫码解锁发起委托：向服务器创建扫码登录会话，返回待编码为二维码的载荷文本
        /// （管理台审批页的 https 链接）；未连接服务器/创建失败返回 null。由 App.xaml.cs 组合根桥接 <c>IServerGateway</c>。
        /// </summary>
        public static Func<Task<string?>>? QrUnlockBeginAsync { get; set; }

        /// <summary>
        /// 扫码解锁等待委托：传入载荷与超时秒数，轮询该扫码会话直至审批通过（返回 true）。
        /// 约定：解锁弹窗内扫码审批仅视为「解锁授权」，不切换当前登录身份。由 App.xaml.cs 组合根桥接 <c>IServerGateway</c>。
        /// </summary>
        public static Func<string, int, CancellationToken, Task<bool>>? QrUnlockWaitAsync { get; set; }

        /// <summary>
        /// 扫码解锁注销委托：停码/离页/关窗时通知平台取消仍待审批的会话（幂等、尽力而为）。
        /// 由 App.xaml.cs 组合根桥接 <c>IServerGateway.CancelQrLoginAsync</c>；未装配时仅为本地停码。
        /// </summary>
        public static Func<string, Task>? QrUnlockCancelAsync { get; set; }

        /// <summary>在屏的居中提示弹窗（键→窗口）：同键再来只续文本、不叠加第二个窗，缓解多工位弹窗风暴。仅在 UI 线程访问。</summary>
        private static readonly Dictionary<string, CenteredNoticeWindow> _activeCentered = new();

        /// <summary>在屏的权限解锁弹窗（键→窗口）：与居中提示各自独立去重。仅在 UI 线程访问。</summary>
        private static readonly Dictionary<string, PermissionUnlockWindow> _activeUnlock = new();

        /// <summary>在屏的操作解锁弹窗（键→窗口）：与报警解锁窗独立去重，避免报警去重键被操作请求顶替。仅在 UI 线程访问。</summary>
        private static readonly Dictionary<string, PermissionUnlockWindow> _activeOperationUnlock = new();

        /// <summary>在屏的倒计时重启弹窗（键→窗口）：同键已在屏则忽略重复请求。仅在 UI 线程访问。</summary>
        private static readonly Dictionary<string, RestartCountdownWindow> _activeRestart = new();

        /// <summary>在屏的配置下发确认弹窗（键→窗口）：同键已在屏则忽略重复请求。仅在 UI 线程访问。</summary>
        private static readonly Dictionary<string, ConfigPushConfirmWindow> _activePushConfirm = new();

        // ── 轻快提示（转发 AppMessage，保持其通道/兜底/空消息丢弃逻辑不变） ──
        public static void Info(string message) => AppMessage.Info(message);
        public static void Success(string message) => AppMessage.Success(message);
        public static void Warning(string message) => AppMessage.Warning(message);
        public static void Error(string message) => AppMessage.Error(message);
        public static void WarningGlobal(string message) => AppMessage.WarningGlobal(message);

        /// <summary>按配置切换轻快提示通道（转发 <see cref="AppMessage.ApplyChannelFromSettings"/>）。</summary>
        public static void ApplyChannelFromSettings() => AppMessage.ApplyChannelFromSettings();

        // ── 右下角卡片（转发 AlarmCenter，sticky=true 即"不自动关闭"） ──
        /// <param name="key">去重主键（建议 业务前缀 + 工位/序列号）</param>
        /// <param name="level">级别</param>
        /// <param name="title">卡片标题（工位/主题名）</param>
        /// <param name="message">正文</param>
        /// <param name="ack">是否显示「确认」按钮（Error=true）</param>
        /// <param name="sticky">true=不自动关闭，仅由确认/关闭叉移除</param>
        public static void RaiseCard(string key, AppMessageLevel level, string title, string message, bool ack, bool sticky = false)
            => AlarmCenter.Instance.Raise(key, level, title, message, ack, sticky);

        // ── 居中弹窗（非阻塞） ──
        public static void CenteredAlert(string message, AppMessageLevel level = AppMessageLevel.Info, string? title = null, string? key = null, TimeSpan? autoClose = null)
            => ShowCentered(key, new CenteredNoticeOptions { Title = title, Message = message, Level = level, Buttons = NoticeButtons.Ok, AutoClose = autoClose }, blocking: false);

        public static void CenteredConfirm(string message, AppMessageLevel level = AppMessageLevel.Info, string? title = null, string? key = null, TimeSpan? autoClose = null)
            => ShowCentered(key, new CenteredNoticeOptions { Title = title, Message = message, Level = level, Buttons = NoticeButtons.OkCancel, AutoClose = autoClose }, blocking: false);

        // ── 居中弹窗（阻塞：调用线程等待用户关闭后才返回，对齐老程序 ShowErrorMessage(isInvoke:true)） ──
        public static CenteredNoticeResult CenteredAlertBlocking(string message, AppMessageLevel level = AppMessageLevel.Info, string? title = null, string? key = null)
            => ShowCentered(key, new CenteredNoticeOptions { Title = title, Message = message, Level = level, Buttons = NoticeButtons.Ok }, blocking: true);

        public static CenteredNoticeResult CenteredConfirmBlocking(string message, AppMessageLevel level = AppMessageLevel.Info, string? title = null, string? key = null)
            => ShowCentered(key, new CenteredNoticeOptions { Title = title, Message = message, Level = level, Buttons = NoticeButtons.OkCancel }, blocking: true);

        /// <summary>
        /// 权限解锁居中弹窗（始终阻塞、大尺寸、闪烁）。<see cref="SoftwareSettings.EnableUnlockDialogOnAlarm"/> 为真且校验委托已装配时
        /// 走独立的 <see cref="PermissionUnlockWindow"/>（须输入有解锁权限账号才能关闭），否则降级为普通居中提示（绝不因未接线而卡死或放行）。
        /// </summary>
        public static CenteredNoticeResult PermissionUnlockAlert(string key, string title, string message)
        {
            bool wantUnlock = ConfigManager.Instance.Get<SoftwareSettings>().EnableUnlockDialogOnAlarm;
            if (wantUnlock && UnlockValidator is null)
            {
                AppLogger.Warn("权限解锁弹窗已启用但未装配校验委托，降级为普通居中提示", category: LogCategory.Security);
                wantUnlock = false;
            }

            if (!wantUnlock)
            {
                // 降级：普通居中提示（Error 级、仅「确定」、同样阻塞），不走解锁大窗
                return ShowCentered(key, new CenteredNoticeOptions
                {
                    Title = title,
                    Message = message,
                    Level = AppMessageLevel.Error,
                    Buttons = NoticeButtons.Ok,
                }, blocking: true);
            }

            return ShowUnlock(key, title, message);
        }

        /// <summary>
        /// 设备调试操作权限解锁弹窗（阻塞，解锁成功=Ok 才放行 PLC 下发）。
        /// <see cref="SoftwareSettings.EnableUnlockDialogOnOperation"/> 为真且校验委托已装配时走
        /// <see cref="PermissionUnlockWindow"/>；关闭或未装配时直接放行（返回 Ok，绝不因未接线而卡死）。
        /// 时间宽限（免弹窗口期）由调用方 VM 维护，本方法只负责弹窗与校验。
        /// </summary>
        /// <param name="key">去重主键（建议 工位 + 操作类型）</param>
        /// <param name="title">弹窗标题</param>
        /// <param name="message">弹窗正文（操作说明/风险提示）</param>
        public static CenteredNoticeResult OperationUnlock(string key, string title, string message)
        {
            bool wantUnlock = ConfigManager.Instance.Get<SoftwareSettings>().EnableUnlockDialogOnOperation;
            if (!wantUnlock || UnlockValidator is null)
            {
                // 开关关闭/委托未装配：放行（操作仍受页面权限控制）
                return CenteredNoticeResult.Ok;
            }

            return ShowOperationUnlock(key, title, message);
        }

        // ── 崩溃弹窗（转发 ProgramCrashTip；App.xaml.cs 的未捕获异常处理器仍直用该类走最裸路径） ──
        public static CrashTipResult Crash(string? message, Exception? exception)
        {
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => Crash(message, exception));
            }

            return ProgramCrashTip.ShowCrashTipDialog(message, exception);
        }

        /// <summary>
        /// 倒计时重启确认弹窗（ST-13 下发重启）：居中弹出 <see cref="RestartCountdownWindow"/>，
        /// 倒计时归零或用户点「立即重启」时回调 <paramref name="onConfirmed"/>（调用方在此执行真正的重启），
        /// 「取消自动重启」则不回调。线程编组同 <see cref="ShowCentered"/>（后台线程 BeginInvoke 回 UI）；
        /// 同键已在屏时直接忽略 —— “下发自带重启（RestartAfterApply）”与“独立重启指令（RestartCommand）”
        /// 两路几乎同时到达也只弹一窗、也只重启一次（日志 16:21:02 双实例互斥体现场的反制）。
        /// </summary>
        public static void RestartCountdown(string key, string? title, string message, int seconds, Action onConfirmed)
        {
            ArgumentNullException.ThrowIfNull(onConfirmed);

            if (Application.Current?.Dispatcher is not { } dispatcher)
            {
                return;
            }

            if (!dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => RestartCountdown(key, title, message, seconds, onConfirmed),
                    System.Windows.Threading.DispatcherPriority.Normal);
                return;
            }

            // 已在 UI 线程：同键去重 —— 已有在屏倒计时窗就不再叠加第二个
            if (_activeRestart.ContainsKey(key))
            {
                AppLogger.Warn($"重启倒计时弹窗已在屏，忽略重复请求：{key}", category: LogCategory.System);
                return;
            }

            var window = new RestartCountdownWindow(title, message, seconds);
            _activeRestart[key] = window;
            window.Closed += (_, _) =>
            {
                if (_activeRestart.TryGetValue(key, out RestartCountdownWindow? w) && ReferenceEquals(w, window))
                {
                    _activeRestart.Remove(key);
                }

                // 确认（超时/立即重启）才回调；取消与外力关闭保持安全侧（不重启）。
                // 回调异常只记日志，绝不让表现层事件把 UI 线程打崩。
                if (window.Confirmed)
                {
                    try
                    {
                        onConfirmed();
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error($"重启确认回调异常：{ex.Message}", ex, "NotificationManager", category: LogCategory.System);
                    }
                }
            };
            window.Show();
        }

        /// <summary>
        /// 配置/档案下发确认弹窗：居中弹出 <see cref="ConfigPushConfirmWindow"/>，
        /// 用户点「确认覆盖」时回调 <paramref name="onConfirmed"/>，
        /// 超时（默认60s）或点「取消」时回调 <paramref name="onCancelled"/>。
        /// 线程编组同 <see cref="RestartCountdown"/>；同键去重。
        /// </summary>
        public static void ConfigPushConfirm(string key, string kindDisplay, string backupName, string? sourceDevice, int seconds, Action onConfirmed, Action? onCancelled = null)
        {
            ArgumentNullException.ThrowIfNull(onConfirmed);

            if (Application.Current?.Dispatcher is not { } dispatcher)
            {
                return;
            }

            if (!dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => ConfigPushConfirm(key, kindDisplay, backupName, sourceDevice, seconds, onConfirmed, onCancelled),
                    System.Windows.Threading.DispatcherPriority.Normal);
                return;
            }

            // 同键去重
            if (_activePushConfirm.ContainsKey(key))
            {
                AppLogger.Warn($"配置下发确认弹窗已在屏，忽略重复请求：{key}", category: LogCategory.External);
                return;
            }

            var window = new ConfigPushConfirmWindow(kindDisplay, backupName, sourceDevice, seconds);
            _activePushConfirm[key] = window;
            window.Closed += (_, _) =>
            {
                if (_activePushConfirm.TryGetValue(key, out ConfigPushConfirmWindow? w) && ReferenceEquals(w, window))
                {
                    _activePushConfirm.Remove(key);
                }

                try
                {
                    if (window.Confirmed)
                    {
                        onConfirmed();
                    }
                    else
                    {
                        onCancelled?.Invoke();
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"配置下发确认回调异常：{ex.Message}", ex, "NotificationManager", category: LogCategory.External);
                }
            };
            window.Show();
        }

        /// <summary>
        /// 居中弹窗的统一下发口：负责线程编组 + 同键去重续期。
        /// 非阻塞在 UI 线程 <c>Show()</c>；阻塞用 <c>dispatcher.Invoke(ShowDialog)</c>（先 <c>CheckAccess</c>，
        /// 绝不在已是 UI 线程时再 Invoke —— 这是老程序 ShowErrorMessage 已验证、且规避死锁的模型）。
        /// </summary>
        private static CenteredNoticeResult ShowCentered(string? key, CenteredNoticeOptions options, bool blocking)
        {
            if (string.IsNullOrWhiteSpace(options.Message))
            {
                return CenteredNoticeResult.None;
            }

            if (Application.Current?.Dispatcher is not { } dispatcher)
            {
                return CenteredNoticeResult.None;
            }

            if (!dispatcher.CheckAccess())
            {
                if (blocking)
                {
                    return dispatcher.Invoke(() => ShowCentered(key, options, blocking));
                }

                dispatcher.BeginInvoke(() => ShowCentered(key, options, blocking), System.Windows.Threading.DispatcherPriority.Normal);
                return CenteredNoticeResult.None;
            }

            // 已在 UI 线程：同键去重 —— 已有未关闭的同键弹窗只续文本、不叠加第二个窗
            if (key is not null && _activeCentered.TryGetValue(key, out CenteredNoticeWindow? existing))
            {
                existing.RenewMessage(options.Message);
                return CenteredNoticeResult.None;
            }

            CenteredNoticeWindow window = new(options);
            if (key is not null)
            {
                _activeCentered[key] = window;
                window.Closed += (_, _) =>
                {
                    if (_activeCentered.TryGetValue(key, out CenteredNoticeWindow? w) && ReferenceEquals(w, window))
                    {
                        _activeCentered.Remove(key);
                    }
                };
            }

            if (blocking)
            {
                window.ShowDialog();
                return window.Result;
            }

            window.Show();
            return CenteredNoticeResult.None;
        }

        /// <summary>
        /// 权限解锁弹窗的统一下发口：始终阻塞，线程编组 + 同键去重续期口径与 <see cref="ShowCentered"/> 一致，
        /// 但走独立的 <see cref="PermissionUnlockWindow"/>（大尺寸 + 闪烁 + 须解锁才能关）。
        /// </summary>
        private static CenteredNoticeResult ShowUnlock(string? key, string title, string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return CenteredNoticeResult.None;
            }

            if (Application.Current?.Dispatcher is not { } dispatcher)
            {
                return CenteredNoticeResult.None;
            }

            if (!dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => ShowUnlock(key, title, message));
            }

            // 已在 UI 线程：同键去重 —— 已有未关闭的同键解锁窗只续文本、不叠加第二个窗
            if (key is not null && _activeUnlock.TryGetValue(key, out PermissionUnlockWindow? existing))
            {
                existing.RenewMessage(message);
                return CenteredNoticeResult.None;
            }

            PermissionUnlockWindow window = new(title, message);
            if (key is not null)
            {
                _activeUnlock[key] = window;
                window.Closed += (_, _) =>
                {
                    if (_activeUnlock.TryGetValue(key, out PermissionUnlockWindow? w) && ReferenceEquals(w, window))
                    {
                        _activeUnlock.Remove(key);
                    }
                };
            }

            window.ShowDialog();
            return window.Result;
        }

        /// <summary>
        /// 操作解锁弹窗的统一下发口：始终阻塞，线程编组 + 同键去重续期口径与 <see cref="ShowUnlock"/> 一致，
        /// 但使用独立去重字典（<see cref="_activeOperationUnlock"/>），不与报警解锁窗互相顶替。
        /// </summary>
        private static CenteredNoticeResult ShowOperationUnlock(string key, string title, string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return CenteredNoticeResult.Cancel;
            }

            if (Application.Current?.Dispatcher is not { } dispatcher)
            {
                return CenteredNoticeResult.Cancel;
            }

            if (!dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => ShowOperationUnlock(key, title, message));
            }

            // 已在 UI 线程：同键去重 —— 已有未关闭的同键解锁窗只续文本；
            // 去重续期命中时返回 None（本轮不放行，由已开窗的用户解锁后重新发起操作）
            if (_activeOperationUnlock.TryGetValue(key, out PermissionUnlockWindow? existing))
            {
                existing.RenewMessage(message);
                return CenteredNoticeResult.None;
            }

            PermissionUnlockWindow window = new(title, message);
            _activeOperationUnlock[key] = window;
            window.Closed += (_, _) =>
            {
                if (_activeOperationUnlock.TryGetValue(key, out PermissionUnlockWindow? w) && ReferenceEquals(w, window))
                {
                    _activeOperationUnlock.Remove(key);
                }
            };

            window.ShowDialog();
            return window.Result;
        }
    }
}
