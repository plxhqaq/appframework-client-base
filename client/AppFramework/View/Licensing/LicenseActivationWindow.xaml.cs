using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Services.Licensing;
using AppFramework.UI.Controls;

namespace AppFramework.View.Licensing;

/// <summary>授权码窗口的用途：启动拦截（不可绕过）或应用内设置（可随时关闭）。</summary>
public enum LicenseActivationMode
{
    /// <summary>启动拦截：置顶 + 强制模态；只能靠重新校验/离线授权码放行，否则只能退出程序。</summary>
    Startup,

    /// <summary>应用内设置：从关于页打开，非置顶、左按钮为「关闭」。</summary>
    Settings,
}

/// <summary>
/// 授权码窗口，一份 XAML 两种用途（<see cref="LicenseActivationMode"/>）：
/// <list type="bullet">
/// <item><b>启动拦截</b>：授权判定为锁定态时模态展示，直到「授权恢复可用」或用户选择退出程序。
/// 默认只摆提示文字与「退出程序 / 重新校验」；机器码与授权码录入区只在离线授权码还能救时展开
/// （管理端已吊销/暂停时不展开，见 <see cref="RenderVerdict"/>）。
/// 关闭路径刻意只有两条（<see cref="OnClosing"/> 拦截标题栏关闭 / Alt+F4）：锁定态下不允许
/// “关掉窗口继续启动”，否则直接点 X 就能绕过授权。</item>
/// <item><b>应用内设置</b>：从「关于 → 授权信息 → 授权码设置」打开，可正常关闭，录入后立即生效。</item>
/// </list>
/// <para>
/// 只展示「机器码 + 复制」与「授权码输入」两段：授权明细（状态/来源/到期/编号）统一在关于页的
/// <see cref="LicenseInfoCard"/> 里看，这里不重复。结果反馈走按钮状态（<see cref="SaveButtonControl"/>），
/// 刻意不弹提示窗——居中提示窗自带 Topmost，会把启动闪屏顶到本窗上方（现场看到的“闪屏抢层”）。
/// 唯一的例外是“码已录入但授权未放行”（<see cref="ShowBlocked"/>）：必须把原因内联写出来，
/// 否则只剩一个对勾、现场会误判为程序卡死。
/// </para>
/// </summary>
public partial class LicenseActivationWindow : System.Windows.Window
{
    private const string LogSource = "License";

    /// <summary>启动拦截期间的在线轮询间隔：管理端签发/续期后不重启也能自动放行。</summary>
    private static readonly TimeSpan StartupPollInterval = TimeSpan.FromSeconds(30);

    private readonly ILicenseService _license;
    private readonly LicenseActivationMode _mode;
    private IDisposable? _subscription;

    /// <summary>启动拦截窗的在线轮询取消源（关窗/放行即取消，应用内设置形态不轮询）。</summary>
    private CancellationTokenSource? _startupPoll;

    /// <summary>已放行关闭（用户点了退出/关闭，或授权刚刚恢复）：此后 <see cref="OnClosing"/> 不再拦截。</summary>
    private bool _allowClose;

    /// <summary>
    /// 上一次判定的「可运行」结果。<see cref="LicenseStateSource.Subscribe"/> 订阅瞬间会回放当前状态，
    /// 若只看 CanRun 就关窗，从关于页打开（本机已授权）的窗口会在一瞬间自己退出。
    /// 因此只在 false → true 的跃迁上自动关闭：既修掉秒关，又保留「录入生效 / 管理端续期后自动关」。
    /// </summary>
    private bool _wasRunnable;

    /// <summary>现场手动展开过机器码折叠行：判定仍不容许录码时也不把它折回去，
    /// 否则“我刚点开的又没了”会被当成界面发疯。</summary>
    private bool _machineCodePinnedOpen;

    public LicenseActivationWindow(ILicenseService license)
        : this(license, LicenseActivationMode.Startup)
    {
    }

    public LicenseActivationWindow(ILicenseService license, LicenseActivationMode mode)
    {
        _license = license ?? throw new ArgumentNullException(nameof(license));
        _mode = mode;
        InitializeComponent();
        WindowWorkAreaFitter.Attach(this);

        if (mode == LicenseActivationMode.Settings)
        {
            ApplySettingsMode();
        }

        RenderMachineCode(_license.State);

        CopyButton.Click += (_, _) => CopyMachineCode();
        ApplyButton.Click += async (_, _) => await ApplyAsync();
        RecheckButton.Click += async (_, _) => await RecheckAsync();
        LeftButton.Click += (_, _) => OnLeftButtonClick();

        // 先取基线再订阅：订阅会立刻回放当前状态（见 _wasRunnable 注释）
        _wasRunnable = _license.State.CanRun;
        _subscription = _license.ObserveState().Subscribe(new ObserverAdapter<LicenseState>(OnStateChanged));

        // 启动拦截：按当前判定定形（决定录入区展不展开、提示文字写什么）。
        // 上面的订阅回放已会走一次 RenderVerdict，但那是 BeginInvoke 异步的，
        // ShowDialog 前不先把形定下来会看到窗口先大后小跳一下。
        if (mode == LicenseActivationMode.Startup)
        {
            RenderVerdict(_license.State);

            // 启动拦截必须有在线通道：开机判定只读本地缓存，管理端的在线签发/续期只能靠这里拿到，
            // 否则现场会被迫去录离线码（RecheckButton 在 XAML 里默认折叠，这里负责打开）。
            RecheckButton.Visibility = Visibility.Visible;
            Loaded += (_, _) => StartStartupPolling();
            Closed += (_, _) => StopStartupPolling();
        }

        Unloaded += (_, _) =>
        {
            StopStartupPolling();
            _subscription?.Dispose();
            _subscription = null;
        };
    }

    /// <summary>
    /// 启动拦截期间主动向服务器查一次在线授权（首轮立即执行，之后每 <see cref="StartupPollInterval"/> 一次）。
    /// 管理端签发/续期后，判定跃迁为可运行，窗口由 <see cref="OnStateChanged"/> 自动关闭。
    /// </summary>
    private void StartStartupPolling()
    {
        if (_startupPoll is not null || _allowClose)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _startupPoll = cts;
        _ = Task.Run(() => PollOnlineAsync(cts));
    }

    private void StopStartupPolling()
    {
        try
        {
            _startupPoll?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 轮询已自行收尾
        }
    }

    private async Task PollOnlineAsync(CancellationTokenSource cts)
    {
        CancellationToken token = cts.Token;
        string? lastSignature = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (_allowClose || _wasRunnable)
                {
                    return;
                }

                try
                {
                    LicenseState state = await _license.RefreshAsync(token).ConfigureAwait(false);
                    // 只记“有变化”的一行：授权窗可能整夜挂着，不能每 30 秒刷日志
                    string signature = $"{state.Status}|{state.OnlineReachable}|{state.ServerStatus}|{state.Message}";
                    if (!string.Equals(signature, lastSignature, StringComparison.Ordinal))
                    {
                        lastSignature = signature;
                        AppLogger.Info(
                            $"授权窗在线轮询：{state.Status}（在线可达 {state.OnlineReachable?.ToString() ?? "未查询"}，可运行 {state.CanRun}）。",
                            LogSource,
                            category: LogCategory.Security);
                    }

                    if (state.CanRun)
                    {
                        // 状态跃迁负责在 UI 线程关窗，这里只收尾
                        return;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("授权窗在线轮询失败（稍后重试）：" + ex.Message, LogSource, category: LogCategory.Security);
                }

                try
                {
                    await Task.Delay(StartupPollInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
        finally
        {
            if (Interlocked.Exchange(ref _startupPoll, null) == cts)
            {
                cts.Dispose();
            }
        }
    }

    /// <summary>
    /// 「应用内设置」形态：非置顶、居中于主窗、说明换中性口径、左按钮变「关闭」。
    /// 文案用绑定而不是直接赋值，语言切换仍能自动刷新（不另抄一份 XAML）。
    /// </summary>
    private void ApplySettingsMode()
    {
        Topmost = false;
        // 枚举与属性同名：写成全名，避免被解析成实例属性
        WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;

        BindText(this, System.Windows.Window.TitleProperty, "LIC_Set_Title");
        BindText(TitleText, System.Windows.Controls.TextBlock.TextProperty, "LIC_Set_Title");
        BindText(DescText, System.Windows.Controls.TextBlock.TextProperty, "LIC_Set_Desc");

        // Brush/Style 均写全名：本工程 UseWindowsForms=true + ImplicitUsings，
        // 直接写会与 System.Drawing 的同名类型歧义
        LeftButton.Style = TryFindResource("SettingButtonStyle") as System.Windows.Style ?? LeftButton.Style;
        BindText(LeftButton, System.Windows.Controls.ContentControl.ContentProperty, "LIC_Set_Close");

        // 应用内设置窗：录入区常驻（这里就是来录码的），且不摆「重新校验」——
        // RecheckButton 在 XAML 里默认就是 Collapsed，只给启动拦截形态用；
        // 关于页的授权信息卡已能重算，多一个按钮只会挤窄卡内空间。
        ShowFullInput();
    }

    /// <summary>
    /// 摆出完整录入区（机器码 + 授权码）并收起机器码折叠头：
    /// 应用内设置窗与「离线码还有救」的启动判定共用这一种形态。
    /// </summary>
    private void ShowFullInput()
    {
        _machineCodePinnedOpen = false;
        MachineCodeToggle.Visibility = Visibility.Collapsed;
        SetMachineCodeOpen(open: true);
        OfflineCodeArea.Visibility = Visibility.Visible;
        ApplyButton.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 启动拦截形态的「按判定结果定形」（<see cref="LicenseActivationMode.Startup"/> 专用）：
    /// <list type="bullet">
    /// <item>提示文字取服务层当时的判定说明（吊销/暂停/宽限期满/时钟回拨各有各的话）；
    /// 若本次连不上授权服务器，再补一句“现在只能靠离线授权码”，否则现场会反复点重新校验等一个不会来的回复。</item>
    /// <item>机器码与授权码录入区只在「离线码还有救」时展开：管理端意志（吊销/暂停）优先于离线码，
    /// 这两种情况摆一个注定无效的输入框只会误导现场去反复试码；其余锁定（含服务器断开、
    /// 本机从未授权、在线授权已过期）都保留录码入口。离线码无效时机器码降为一条只读折叠行
    /// （<see cref="OnMachineCodeToggleClick"/>），现场仍能把机器码报给管理端。</item>
    /// </list>
    /// </summary>
    private void RenderVerdict(LicenseState state)
    {
        // 吊销/暂停与时钟回拨下离线码注定无效（Evaluate 不许它推翻管理端意志）
        bool offlineCodeHelpless = state.ServerStatus is LicenseStatusKind.Revoked or LicenseStatusKind.Suspended
            || state.ClockTampered;

        string message = state.Message ?? string.Empty;
        if (!state.CanRun && !offlineCodeHelpless)
        {
            // 在线结论分三种：未查（启动本地判定）/ 查不通（只能靠离线码）/ 查通了但没授权
            // （管理端签发或续期后本窗轮询会自动放行，不必等重启）。查不通时把平台原文带上，
            // 现场才能区分“产品键/账号建错”与“真的断网”。
            string? hint = state.OnlineReachable switch
            {
                false => state.QueryMessage is { Length: > 0 } reason
                    ? L("LIC_Act_OfflineHint") + Environment.NewLine + L("LIC_Act_QueryFailed", reason)
                    : L("LIC_Act_OfflineHint"),
                true => L("LIC_Act_OnlineNoLicense"),
                _ => null,
            };

            if (hint is not null)
            {
                message = message.Length == 0 ? hint : message + Environment.NewLine + hint;
            }
        }

        VerdictText.Text = message;
        VerdictText.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (!offlineCodeHelpless)
        {
            ShowFullInput();
            return;
        }

        // 授权码输入与「授权码激活」同进退：这两种情况摆一个注定无效的输入框，
        // 只会误导现场反复试码
        OfflineCodeArea.Visibility = Visibility.Collapsed;
        ApplyButton.Visibility = Visibility.Collapsed;

        // 机器码改成只读折叠行：吊销/暂停下现场仍可能要把机器码报给管理端，
        // 所以默认收起但留入口（点开展开后即使再次重算也不再折回）
        MachineCodeToggle.Visibility = Visibility.Visible;
        SetMachineCodeOpen(_machineCodePinnedOpen);
    }

    /// <summary>机器码折叠行开关：只决定机器码那一段的展开态，不会带出授权码输入框。</summary>
    private void OnMachineCodeToggleClick(object sender, RoutedEventArgs e)
    {
        bool open = MachineCodeToggle.IsChecked == true;
        _machineCodePinnedOpen = open;
        SetMachineCodeOpen(open);
    }

    /// <summary>统一写机器码展开态（正文显隐 + 箭头转向 + 开关本身），避免三个地方各写一半。</summary>
    private void SetMachineCodeOpen(bool open)
    {
        MachineCodeBlock.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MachineCodeChevronRotate.Angle = open ? 180 : 0;
        MachineCodeToggle.IsChecked = open;
    }

    /// <summary>
    /// 打开快捷服务器连接设置（首次部署用）：独立窗口可配置地址与设备凭据并测试连通性，
    /// 关掉它不影响授权窗的拦截逻辑。Owner 取本窗，保证居中与置顶层级跟随；
    /// 本窗在启动拦截形态是 Topmost，子窗也置顶，否则会被压在下面。
    /// </summary>
    private void OnServerSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new AppFramework.View.Setting.ServerConnectionQuickWindow { Owner = this };
            if (Topmost)
            {
                dialog.Topmost = true;
            }

            dialog.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            AppLogger.Error("打开快捷服务器连接设置失败：" + ex.Message, ex, LogSource, category: LogCategory.Config);
        }
    }

    /// <summary>
    /// 重新校验：发一次在线判定。放行路径统一由 <see cref="OnStateChanged"/> 的 false → true 跃迁负责
    /// （服务层会推流，不在这里再 Close 一次）；未放行则只把按钮置为失败态并留在本窗，
    /// 同时按新判定重定形（断开时才会展开录码区）。
    /// </summary>
    private async Task RecheckAsync()
    {
        RecheckButton.SaveButtonState = SaveButtonState.Saving;
        HideBlocked();
        try
        {
            LicenseState state = await _license.RefreshAsync();
            if (_allowClose)
            {
                // 已由状态跃迁放行并关窗（BeginInvoke 回调可能比本行续体先到）
                return;
            }

            if (_mode == LicenseActivationMode.Startup)
            {
                RenderVerdict(state);
            }

            AppLogger.Info(
                $"授权窗重新校验结果：{state.Status}（可运行 {state.CanRun}，在线可达 {state.OnlineReachable?.ToString() ?? "未查询"}）。",
                LogSource,
                category: LogCategory.Security);
            RecheckButton.SaveButtonState = state.CanRun ? SaveButtonState.Success : SaveButtonState.Failed;
        }
        catch (Exception ex)
        {
            AppLogger.Error("授权窗重新校验失败：" + ex.Message, ex, LogSource, category: LogCategory.Security);
            RecheckButton.SaveButtonState = SaveButtonState.Failed;
        }
    }

    /// <summary>把指定属性绑到语言资源上（<c>[键]</c> 索引器，语言切换自动刷新）。</summary>
    private static void BindText(System.Windows.DependencyObject target, System.Windows.DependencyProperty property, string key) =>
        BindingOperations.SetBinding(target, property, new System.Windows.Data.Binding($"[{key}]") { Source = LanguageManager.Instance });

    /// <summary>机器码：判定结果里带就用它，为空回落服务的机器码（与旧授权卡片同口径）。</summary>
    private void RenderMachineCode(LicenseState state)
    {
        MachineCodeTextBox.Text = string.IsNullOrWhiteSpace(state.DeviceCode) ? _license.DeviceCode : state.DeviceCode;
    }

    private void CopyMachineCode()
    {
        string code = MachineCodeTextBox.Text;
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(code);
            CopyButton.SaveButtonState = SaveButtonState.Success;
        }
        catch (Exception ex)
        {
            // 远程桌面/剪贴板被占时 SetText 会抛：按钮显叉号，原因只写安全日志
            CopyButton.SaveButtonState = SaveButtonState.Failed;
            AppLogger.Warn(
                string.Format(CultureInfo.CurrentCulture, L("LIC_Card_CopyFailed"), ex.Message),
                LogSource,
                category: LogCategory.Security);
        }
    }

    /// <summary>
    /// 录入授权码：成功后窗口由状态跃迁自动关闭（见 <see cref="OnStateChanged"/>），这里只负责按钮反馈。
    /// 失败一律只说“授权码无效”，真实原因（机器码不符/已过期/验签失败）只写安全日志。
    /// </summary>
    private async Task ApplyAsync()
    {
        string code = OfflineCodeTextBox.Text;
        if (string.IsNullOrWhiteSpace(code))
        {
            // 空输入不打扰服务层：按钮显叉号并把焦点交回输入框
            ApplyButton.SaveButtonState = SaveButtonState.Failed;
            OfflineCodeTextBox.Focus();
            return;
        }

        ApplyButton.SaveButtonState = SaveButtonState.Saving;
        HideBlocked();
        try
        {
            LicenseApplyResult result = await _license.ApplyOfflineCodeAsync(code);
            if (result.Success && result.State.CanRun)
            {
                ApplyButton.SaveButtonState = SaveButtonState.Success;
                OfflineCodeTextBox.Text = string.Empty;
                return;
            }

            if (result.Success)
            {
                // 码本身合法（验签/机器码/期限都过），但判定仍不可运行：
                // 管理端已吊销/暂停这台设备，或本机时钟被判回拨——按判定规则“管理端意志最高”，
                // 离线码不能推翻。此时绝不显示对勾（只看到 ok 而进不了程序会被当成程序卡住），
                // 而是显叉号 + 把服务层的原因内联展示，让现场知道要找管理端恢复而不是反复试码。
                ShowBlocked(result.State.Message);
                return;
            }

            AppLogger.Warn("离线授权码校验未通过：" + (result.Message ?? "（无说明）"), LogSource, category: LogCategory.Security);
            ApplyButton.SaveButtonState = SaveButtonState.Failed;
        }
        catch (Exception ex)
        {
            AppLogger.Error("录入离线授权码失败：" + ex.Message, ex, LogSource, category: LogCategory.Security);
            ApplyButton.SaveButtonState = SaveButtonState.Failed;
        }
    }

    /// <summary>
    /// 录码成功但未放行：按钮显叉号，并把服务层当时的判定说明内联展示（如「授权已被吊销，请联系供应商」）。
    /// 不弹提示窗，避免把启动闪屏顶到本窗上方。
    /// </summary>
    private void ShowBlocked(string? reason)
    {
        ApplyButton.SaveButtonState = SaveButtonState.Failed;
        string detail = string.IsNullOrWhiteSpace(reason) ? string.Empty : reason;
        AppLogger.Warn(
            $"离线授权码已录入但授权未放行：{(detail.Length > 0 ? detail : "（无说明）")}",
            LogSource,
            category: LogCategory.Security);
        ResultText.Text = detail;
        ResultPanel.Visibility = Visibility.Visible;
    }

    /// <summary>清除上一次的「未放行」提示（重试前与授权恢复后都要收回，否则红字会残留误导）。</summary>
    private void HideBlocked()
    {
        ResultPanel.Visibility = Visibility.Collapsed;
        ResultText.Text = string.Empty;
    }

    private void OnLeftButtonClick()
    {
        if (_mode == LicenseActivationMode.Settings)
        {
            _allowClose = true;
            Close();
            return;
        }

        Quit();
    }

    /// <summary>
    /// 状态跃迁到「可运行」时自动关闭：录入有效码后立即生效，管理端实时续期也同样能放行。
    /// 注意只在 false → true 上触发——订阅时的首次回放（CanRun 已为 true）不会误关窗口。
    /// </summary>
    private void OnStateChanged(LicenseState state)
    {
        RenderMachineCode(state);

        if (state.CanRun)
        {
            // 授权已可用：收回上一次录码被阻断的红字（应用内设置形态不会关窗，不收回会长期残留）
            HideBlocked();
        }

        if (_mode == LicenseActivationMode.Startup)
        {
            // 监控循环推来的新判定也要重定形（管理端中途恢复/吊销、或网络恢复后拿到真实事实态）
            RenderVerdict(state);
        }

        if (state.CanRun && !_wasRunnable && !_allowClose)
        {
            AppLogger.Info($"授权已恢复为 {state.Status}，关闭授权窗。", LogSource, category: LogCategory.Security);
            _allowClose = true;
            _wasRunnable = state.CanRun;
            Close();
            // 关窗遥测：现场出现过「关了窗但进不去系统」，这行与下一条 ShowDialog 返回日志
            // 把 Close 同步收尾段与启动续跑段切开，卡死时按最后一条落在哪侧定位。
            AppLogger.Debug("授权窗自动放行关闭调用已返回。", LogSource, category: LogCategory.Security);
            return;
        }

        _wasRunnable = state.CanRun;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 应用内设置形态，或已放行（退出/关闭/授权恢复）：关窗就是关窗
        if (_mode == LicenseActivationMode.Settings || _allowClose)
        {
            base.OnClosing(e);
            return;
        }

        // 启动拦截：标题栏关闭 / Alt+F4 一律转成「退出程序」，避免关窗即绕过授权
        e.Cancel = true;
        Quit();
    }

    /// <summary>退出整个应用（走 Application.Shutdown 以便 OnExit 正常释放互斥体与 Host）。</summary>
    private void Quit()
    {
        _allowClose = true;
        AppLogger.Warn("用户在授权窗选择退出程序。", LogSource, category: LogCategory.Security);

        if (System.Windows.Application.Current is { } app)
        {
            app.Shutdown(1);
            return;
        }

        Environment.Exit(1);
    }

    /// <summary>
    /// 卡片拖动：无边框窗口没有标题栏，整张卡就是拖动区；
    /// 起点落在输入框/按钮上时跳过（否则会吃掉选中文字与点击）。
    /// </summary>
    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsWithinInteractiveControl(source))
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove 仅在左键按下态有效；极端竞态下鼠标已抬起则忽略
        }
    }

    private static bool IsWithinInteractiveControl(DependencyObject source)
    {
        while (source is not null && source is not System.Windows.Window)
        {
            // 全名：System.Windows.Forms 里也有 TextBoxBase / ButtonBase
            if (source is System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.ButtonBase)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private static string L(string key) => LanguageManager.Instance[key];

    /// <summary>取语言键并格式化（带参文案必须走这里，否则 {0} 会原样显示）。</summary>
    private static string L(string key, params object[] args) =>
        args.Length == 0 ? L(key) : string.Format(LanguageManager.Instance[key], args);

    /// <summary>
    /// BCL 观察器薄适配：把 <see cref="IObservable{T}"/> 接到委托上，回调统一回 UI 线程执行。
    /// 不用 System.Reactive 的 Subscribe(Action) 扩展：本工程编译图里它会与 ReactiveUI 的订阅扩展产生歧义。
    /// </summary>
    private sealed class ObserverAdapter<T> : IObserver<T>
    {
        private readonly Action<T> _onNext;

        public ObserverAdapter(Action<T> onNext) => _onNext = onNext;

        public void OnNext(T value)
        {
            if (System.Windows.Application.Current is not { } app)
            {
                return;
            }

            app.Dispatcher.BeginInvoke(new Action(() => _onNext(value)));
        }

        public void OnError(Exception error) =>
            AppLogger.Error("授权窗观察器异常：" + error.Message, error, LogSource, category: LogCategory.Security);

        public void OnCompleted()
        {
            // 状态流不会完流（进程存活期内始终有效）
        }
    }
}
