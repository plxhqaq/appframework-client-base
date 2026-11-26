using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Resources.StyleManager;
using AppFramework.UI.Notifications;
using HandyControl.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 权限解锁弹窗：独立于居中提示的「紧急信息」醒目提醒窗——尺寸更大、顶部横幅红/黑闪烁，
    /// 须输入拥有解锁权限的账号密码才能关闭。交互口径完全对齐老程序 ErrorView：
    /// 凭据校验不通过时拒绝关闭（含点窗口叉，见 <see cref="OnClosing"/>），清空两框并内联提示；
    /// 校验通过才记 <c>AppLogger.Info</c> 并放行。始终阻塞使用（由 <see cref="NotificationManager"/> 以 ShowDialog 承载）。
    /// </summary>
    public partial class PermissionUnlockWindow : AntWindow
    {
        private static readonly Brush BannerRedBrush = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
        private static readonly Brush BannerDarkBrush = new SolidColorBrush(Color.FromRgb(0x21, 0x21, 0x21));

        private string _message;
        private DispatcherTimer? _blinkTimer;
        private bool _blinkOn;

        /// <summary>是否已凭据校验通过（唯一允许关闭的凭据）</summary>
        private bool _unlocked;

        // 扫码解锁：无 VM，页签实例子化后由代码直推 QrLoginPanel 依赖属性；审批经反向推送自动放行。
        private const int QrExpireMinutes = 10;
        private QrLoginPanel? _qrPanel;
        private BitmapSource? _qrImage;
        private string _qrRemaining = string.Empty;
        private bool _qrExpired;
        private DispatcherTimer? _qrTimer;
        private CancellationTokenSource? _qrCts;
        private DateTime _qrDeadlineUtc;
        // 当前二维码载荷：停码时据此外发注销，避免管理台留下可反复审批的待处理单。
        private string? _qrPayload;

        /// <summary>用户操作结果（解锁成功为 Ok，其余 None）</summary>
        public CenteredNoticeResult Result { get; private set; } = CenteredNoticeResult.None;

        public PermissionUnlockWindow(string title, string message)
        {
            _message = message ?? string.Empty;

            InitializeComponent();
            ApplyContent(title, _message);

            if (Application.Current?.MainWindow is { } main && !ReferenceEquals(main, this))
            {
                Owner = main;
            }

            // 打开淡入由基类 AntWindow 统一承载（OnContentRendered），此处不再重复，避免二次闪烁
            StartBlink();
        }

        /// <summary>去重续期：同键弹窗已在屏时只更新正文，不叠加第二个窗。</summary>
        public void RenewMessage(string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                _message = message;
                MessageText.Text = message;
            }
        }

        private void ApplyContent(string title, string message)
        {
            BannerText.Text = LanguageManager.Instance["NU_Unlock_Banner"];
            TitleText.Text = title;
            MessageText.Text = message;
            UnlockPromptText.Text = LanguageManager.Instance["NU_Unlock_Prompt"];
            OkButton.Content = LanguageManager.Instance["NU_Unlock_Confirm"];
            // 平台 REST 已配置时展示「单次登录密钥」「扫码」两页签；未就绪的页签移除（UniformGrid 会给 Collapsed 项留空槽，故 Items.Remove）。
            // 只剩「账号密码」一页时隐藏分段页签条（ShowTabStrip 默认 false）。
            bool restAvailable = NotificationManager.SingleKeyUnlockAvailable?.Invoke() == true;
            bool keyReady = restAvailable && NotificationManager.SingleKeyUnlockAsync is not null;
            bool qrReady = restAvailable
                && NotificationManager.QrUnlockBeginAsync is not null
                && NotificationManager.QrUnlockWaitAsync is not null;
            if (!keyReady)
            {
                UnlockTabs.Items.Remove(KeyTabItem);
            }
            if (!qrReady)
            {
                UnlockTabs.Items.Remove(QrTabItem);
            }
            UnlockTabs.ShowTabStrip = keyReady || qrReady;
            UnlockTabs.SelectionChanged += OnUnlockTabsSelectionChanged;
            Loaded += (_, _) => UserNameBox.Focus();
        }

        /// <summary>
        /// 单一解锁按钮：按当前页签分发。
        /// 账号密码页走 <see cref="NotificationManager.UnlockValidator"/>（同步，不过则拒绝关闭，对齐老 ErrorView）；
        /// 单次密钥页走 <see cref="UnlockWithSingleKeyAsync"/>（仅向服务器校验密钥、不切换登录身份，通过即放行关闭）。
        /// </summary>
        private async void OkButton_Click(object sender, RoutedEventArgs e)
        {
            // 扫码页：审批经反向推送自动放行，Ok 不参与账号/密钥校验（未起码时兜底起一次）。
            if (UnlockTabs.SelectedItem == QrTabItem)
            {
                if (_qrCts is null && !_qrExpired)
                {
                    StartQr();
                }
                return;
            }

            if (UnlockTabs.SelectedItem == KeyTabItem)
            {
                await UnlockWithSingleKeyAsync();
                return;
            }

            string userName = UserNameBox.Text?.Trim() ?? string.Empty;
            string password = PasswordBox.Password ?? string.Empty;

            bool verified = NotificationManager.UnlockValidator?.Invoke(userName, password) ?? false;
            if (!verified)
            {
                ErrorText.Text = LanguageManager.Instance["NU_Unlock_VerifyFailed"];
                ErrorText.Visibility = Visibility.Visible;
                UserNameBox.Clear();
                PasswordBox.Clear();
                UserNameBox.Focus();
                return; // 校验不过：拒绝关闭（对齐老 ErrorView）
            }

            AppLogger.Info($"用户{userName}解锁弹窗：{_message}", category: LogCategory.Security);
            _unlocked = true;
            Result = CenteredNoticeResult.Ok;
            Close();
        }

        /// <summary>
        /// 单次登录密钥解锁通道（仅向服务器校验密钥有效性、不切换当前登录身份）：校验通过即放行关闭。
        /// 委托未装配（服务器未连接）时该页签已被移除，这里再兜一层空检查。
        /// </summary>
        private async Task UnlockWithSingleKeyAsync()
        {
            string key = SingleKeyInput.Key?.Trim() ?? string.Empty;
            Func<string, Task<bool>>? validator = NotificationManager.SingleKeyUnlockAsync;
            if (key.Length == 0 || validator is null)
            {
                ErrorText.Text = LanguageManager.Instance["NU_Unlock_SingleKeyFailed"];
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            OkButton.IsEnabled = false;
            try
            {
                bool ok = await validator(key).ConfigureAwait(true);
                if (ok)
                {
                    AppLogger.Info($"单次登录密钥解锁弹窗：{_message}", category: LogCategory.Security);
                    _unlocked = true;
                    Result = CenteredNoticeResult.Ok;
                    Close();
                    return;
                }

                ErrorText.Text = LanguageManager.Instance["NU_Unlock_SingleKeyFailed"];
                ErrorText.Visibility = Visibility.Visible;
                SingleKeyInput.Clear();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"单次登录密钥解锁失败：{ex.Message}", ex, "PermissionUnlock", category: LogCategory.Security);
                ErrorText.Text = ex.Message;
                ErrorText.Visibility = Visibility.Visible;
            }
            finally
            {
                OkButton.IsEnabled = true;
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // 未通过凭据校验一律拒绝关闭（含用户点窗口叉），必须靠有解锁权限的账号放行
            if (!_unlocked)
            {
                e.Cancel = true;
                return;
            }

            StopQr();
            StopBlink();
            base.OnClosing(e);
        }

        private void StartBlink()
        {
            _blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _blinkTimer.Tick += (_, _) =>
            {
                _blinkOn = !_blinkOn;
                BannerBorder.Background = _blinkOn ? BannerDarkBrush : BannerRedBrush;
            };
            _blinkTimer.Start();
        }

        private void StopBlink()
        {
            _blinkTimer?.Stop();
            _blinkTimer = null;
        }

        protected override void OnClosed(EventArgs e)
        {
            StopQr();
            StopBlink();
            base.OnClosed(e);
        }

        // ===== 扫码解锁 =====

        private void OnUnlockTabsSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, UnlockTabs))
            {
                return;
            }

            if (ReferenceEquals(UnlockTabs.SelectedItem, QrTabItem))
            {
                StartQr();
            }
            else
            {
                StopQr();
            }
        }

        private void QrPanel_Loaded(object sender, RoutedEventArgs e)
        {
            _qrPanel = (QrLoginPanel)sender;
            _qrPanel.RefreshRequested += OnQrRefreshRequested;
            ApplyQrState();
        }

        private void QrPanel_Unloaded(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(_qrPanel, sender))
            {
                _qrPanel!.RefreshRequested -= OnQrRefreshRequested;
                _qrPanel = null;
            }
        }

        private void OnQrRefreshRequested(object? sender, EventArgs e) => StartQr();

        private void StartQr() => _ = StartQrCoreAsync();

        private async Task StartQrCoreAsync()
        {
            StopQr();
            _qrImage = null;
            _qrRemaining = string.Empty;
            _qrExpired = false;
            ApplyQrState();

            Func<Task<string?>>? begin = NotificationManager.QrUnlockBeginAsync;
            if (begin is null)
            {
                _qrExpired = true;
                _qrRemaining = LanguageManager.Instance["LIV_QrLoginUnavailableText"];
                ApplyQrState();
                return;
            }

            string? payload;
            try
            {
                payload = await begin().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _qrExpired = true;
                _qrRemaining = ex.Message;
                ApplyQrState();
                return;
            }

            if (payload is null)
            {
                _qrExpired = true;
                _qrRemaining = LanguageManager.Instance["LIV_QrLoginUnavailableText"];
                ApplyQrState();
                return;
            }

            try
            {
                _qrImage = QRCodeHelper.Generate(payload, 240, 240);
            }
            catch (Exception ex)
            {
                _qrExpired = true;
                _qrRemaining = ex.Message;
                ApplyQrState();
                return;
            }

            _qrExpired = false;
            _qrDeadlineUtc = DateTime.UtcNow.AddMinutes(QrExpireMinutes);
            _qrPayload = payload;
            _qrCts = new CancellationTokenSource();
            CancellationToken ct = _qrCts.Token;
            _qrTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _qrTimer.Tick += (_, _) => UpdateQrCountdown();
            _qrTimer.Start();
            UpdateQrCountdown();

            _ = WaitQrAsync(payload, ct);
        }

        private async Task WaitQrAsync(string payload, CancellationToken ct)
        {
            try
            {
                Func<string, int, CancellationToken, Task<bool>>? wait = NotificationManager.QrUnlockWaitAsync;
                if (wait is null)
                {
                    return;
                }

                bool ok = await wait(payload, QrExpireMinutes * 60, ct).ConfigureAwait(true);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (ok)
                {
                    AppLogger.Info($"扫码解锁弹窗：{_message}", category: LogCategory.Security);
                    // 已批准：会话已有结论，停码不必再通知服务端取消。
                    _qrPayload = null;
                    _unlocked = true;
                    Result = CenteredNoticeResult.Ok;
                    Close();
                    return;
                }

                // 超时/失败：落回过期遮罩，提示可刷新。
                _qrTimer?.Stop();
                _qrExpired = true;
                _qrRemaining = LanguageManager.Instance["LIV_QrExpiredText"];
                ApplyQrState();
            }
            catch (OperationCanceledException)
            {
                // 主动刷新/离页取消：忽略。
            }
            catch (Exception ex)
            {
                _qrExpired = true;
                _qrRemaining = ex.Message;
                ApplyQrState();
            }
        }

        private void UpdateQrCountdown()
        {
            TimeSpan remaining = _qrDeadlineUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                _qrRemaining = string.Empty;
                _qrExpired = true;
                _qrTimer?.Stop();
            }
            else
            {
                _qrRemaining = $"{LanguageManager.Instance["LIV_QrRemainingPrefix"]}{remaining.ToString(@"mm\:ss")}";
            }
            ApplyQrState();
        }

        private void ApplyQrState()
        {
            if (_qrPanel is null)
            {
                return;
            }

            _qrPanel.QrImage = _qrImage;
            _qrPanel.RemainingText = _qrRemaining;
            _qrPanel.IsExpired = _qrExpired;
        }

        private void StopQr()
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
            Func<string, Task>? cancel = NotificationManager.QrUnlockCancelAsync;
            if (payload is not null && cancel is not null)
            {
                // 停码即注销：解锁扫码与登录扫码共用平台会话，离页不撤单会在管理台留下幽灵待审批。
                _ = CancelSafelyAsync(cancel, payload);
            }
        }

        private static async Task CancelSafelyAsync(Func<string, Task> cancel, string payload)
        {
            try
            {
                await cancel(payload).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"扫码解锁会话取消失败：{ex.Message}", category: LogCategory.Security);
            }
        }
    }
}
