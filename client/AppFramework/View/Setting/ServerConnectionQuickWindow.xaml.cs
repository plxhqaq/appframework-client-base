using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Server.Shared.Enums;
using AppFramework.UI.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.View.Setting;

/// <summary>
/// 快捷服务器连接设置窗（授权码输入页的独立入口）：只摆首次连通必需项
/// （启用开关 / 服务地址 / Hub 地址 / AppKey / ApiKey / 产品键），配「实时状态 + 测试连接」。
/// <para>
/// 保存只回写本窗编辑的字段，其余 <see cref="ServerConnectionSettings"/> 字段（心跳、重连、设备名等）
/// 原样保留；保存成功后主动按新配置重连网关（程序内保存不会触发配置文件监听）。
/// 「测试连接」按当前输入向平台换一次 M2M 令牌（与网关同地址解析、同权限集），
/// 不保存也能验证地址与凭据，且不触碰网关状态与令牌缓存。
/// </para>
/// <para>
/// 连不上服务器不影响离线使用：授权仍可走离线授权码，更新与备份可联网后重试。
/// </para>
/// </summary>
public partial class ServerConnectionQuickWindow : System.Windows.Window
{
    private const string LogSource = "ServerGateway";
    private const string HubPath = "/hubs/devices";

    private readonly IServerGateway? _gateway;
    private readonly DependencyPropertyDescriptor? _apiKeyDescriptor;
    private IDisposable? _stateSubscription;
    private CancellationTokenSource? _testCts;

    /// <summary>上一次的服务地址文本：用于判断 Hub 地址是否仍由它推导，避免改了地址 Hub 仍连旧机器。</summary>
    private string _baseUrlForHub = string.Empty;

    /// <summary>
    /// 上一次「测试连接」是否换到令牌。网关未启用/未保存/设备通道未连上时状态仍是离线，
    /// 但服务器本身可达——状态条据此换成「服务器可达（设备通道离线）」，避免与测试结果自相矛盾。
    /// 地址或凭据一改即失效（旧的探测结论不再代表当前输入）。
    /// </summary>
    private bool _probeReachable;

    public ServerConnectionQuickWindow()
    {
        InitializeComponent();
        WindowWorkAreaFitter.Attach(this);

        _gateway = ResolveGateway();
        LoadSettings();
        RenderGatewayState(_gateway?.State ?? ServerConnectionState.Disabled);
        if (_gateway is not null)
        {
            _stateSubscription = _gateway.ObserveState()
                .Subscribe(new ObserverAdapter<ServerConnectionState>(RenderGatewayState));
        }

        // ApiKey 仍是 HC PasswordBox：Password 为普通 CLR 属性（无变更通知），IsSafeEnabled=False 时
        // 模板会把值同步到 UnsafePassword DP；用 DP 描述符监听它来刷新「凭据未填」警示。
        _apiKeyDescriptor = DependencyPropertyDescriptor
            .FromProperty(HandyControl.Controls.PasswordBox.UnsafePasswordProperty, typeof(HandyControl.Controls.PasswordBox));
        _apiKeyDescriptor?.AddValueChanged(ApiKeyBox, OnCredentialValueChanged);

        TestButton.Click += async (_, _) => await TestConnectionAsync();

        Loaded += (_, _) => BaseUrlBox.Focus();
        Closed += (_, _) =>
        {
            _testCts?.Cancel();
            _testCts?.Dispose();
            _testCts = null;
            _stateSubscription?.Dispose();
            _stateSubscription = null;
            _apiKeyDescriptor?.RemoveValueChanged(ApiKeyBox, OnCredentialValueChanged);
        };
    }

    /// <summary>取网关单例（仅用于展示实时状态；解析失败时窗口照常可配置/保存/测试）。</summary>
    private static IServerGateway? ResolveGateway()
    {
        try
        {
            if (System.Windows.Application.Current is not App)
            {
                return null;
            }

            return App.RootServiceProvider?.GetService<IServerGateway>();
        }
        catch (Exception ex)
        {
            AppLogger.Warn(
                "解析服务器网关失败，快捷设置窗不显示实时连接状态：" + ex.Message,
                LogSource,
                category: LogCategory.Config);
            return null;
        }
    }

    private void LoadSettings()
    {
        ServerConnectionSettings settings = ConfigManager.Instance.Get<ServerConnectionSettings>();
        var defaults = new ServerConnectionSettings();

        string baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl) ? defaults.BaseUrl : settings.BaseUrl;
        string hubUrl = ServerConnectionSettings.NormalizeHubUrl(settings.HubUrl);
        if (string.IsNullOrWhiteSpace(hubUrl))
        {
            hubUrl = defaults.HubUrl;
        }

        EnabledSwitch.IsChecked = settings.Enabled;
        HubUrlBox.Text = hubUrl;
        _baseUrlForHub = baseUrl;
        BaseUrlBox.Text = baseUrl;
        AppKeyBox.Text = settings.AppKey ?? string.Empty;
        ApiKeyBox.UnsafePassword = settings.ApiKey ?? string.Empty;
        ProductKeyBox.Text = string.IsNullOrWhiteSpace(settings.ProductKey)
            ? AppBranchIdentity.Current
            : settings.ProductKey;

        UpdateCredentialsMissing();
    }

    /// <summary>服务地址变化且 Hub 地址仍由它推导时，同步改写 Hub 地址（同机不同端口/换服务器都跟手改）。</summary>
    private void OnBaseUrlChanged(object sender, TextChangedEventArgs e)
    {
        string newBase = BaseUrlBox.Text;
        string hub = HubUrlBox.Text;
        if (string.IsNullOrWhiteSpace(hub) || HubMatchesBase(hub, _baseUrlForHub))
        {
            string derived = DeriveHub(newBase);
            if (!string.Equals(hub, derived, StringComparison.Ordinal))
            {
                HubUrlBox.Text = derived;
            }
        }

        _baseUrlForHub = newBase;
        InvalidateProbeResult();
    }

    private void OnEnabledChanged(object sender, RoutedEventArgs e) => UpdateCredentialsMissing();

    /// <summary>AppKey 是明文输入框：文本变化同样要刷新「凭据未填」警示并作废上一次探测结论。</summary>
    private void OnAppKeyTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateCredentialsMissing();
        InvalidateProbeResult();
    }

    private void OnCredentialValueChanged(object? sender, EventArgs e)
    {
        UpdateCredentialsMissing();
        InvalidateProbeResult();
    }

    /// <summary>输入变了：上一次探测结论作废，状态条回到网关真实状态。</summary>
    private void InvalidateProbeResult()
    {
        if (!_probeReachable)
        {
            return;
        }

        _probeReachable = false;
        RenderGatewayState(_gateway?.State ?? ServerConnectionState.Disabled);
    }

    private void UpdateCredentialsMissing()
    {
        bool missing = EnabledSwitch.IsChecked == true
            && (string.IsNullOrWhiteSpace(AppKeyBox.Text) || string.IsNullOrWhiteSpace(ApiKeyBox.UnsafePassword));
        CredentialsMissingText.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>当前输入（不读盘）：测试与保存都以界面里正在编辑的值为准。</summary>
    private ServerConnectionSettings BuildEditedSettings() => new()
    {
        Enabled = EnabledSwitch.IsChecked == true,
        BaseUrl = (BaseUrlBox.Text ?? string.Empty).Trim(),
        HubUrl = ServerConnectionSettings.NormalizeHubUrl(HubUrlBox.Text),
        AppKey = (AppKeyBox.Text ?? string.Empty).Trim(),
        ApiKey = (ApiKeyBox.UnsafePassword ?? string.Empty).Trim(),
        ProductKey = (ProductKeyBox.Text ?? string.Empty).Trim(),
    };

    private async Task TestConnectionAsync()
    {
        TestButton.SaveButtonState = SaveButtonState.Saving;
        HideTestResult();

        _testCts?.Dispose();
        _testCts = new CancellationTokenSource();
        try
        {
            ServerConnectionProbeResult result = await ServerConnectionProbe.TestAsync(
                BuildEditedSettings(),
                _testCts.Token);

            if (result.Success)
            {
                TestButton.SaveButtonState = SaveButtonState.Success;
                ShowTestResult(L("QC_Test_Success"), success: true);
                _probeReachable = true;
                RenderGatewayState(_gateway?.State ?? ServerConnectionState.Disabled);
                AppLogger.Info(
                    $"服务器连接测试成功：{BaseUrlBox.Text.Trim()}（令牌到期 {result.TokenExpiresAt:O}）。",
                    LogSource,
                    category: LogCategory.External);
                return;
            }

            TestButton.SaveButtonState = SaveButtonState.Failed;
            ShowTestResult(DescribeFailure(result), success: false);
            _probeReachable = false;
            RenderGatewayState(_gateway?.State ?? ServerConnectionState.Disabled);
            AppLogger.Warn(
                $"服务器连接测试失败（{result.Failure}，码 {result.ApiCode?.ToString() ?? "-"}，HTTP {result.HttpStatus?.ToString() ?? "-"}）：{result.Detail}",
                LogSource,
                category: LogCategory.External);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭/重试取消了上一次探测，不打扰现场
            TestButton.SaveButtonState = SaveButtonState.Default;
        }
        catch (Exception ex)
        {
            TestButton.SaveButtonState = SaveButtonState.Failed;
            ShowTestResult(L("QC_Test_FailedFormat", ex.Message), success: false);
            _probeReachable = false;
            RenderGatewayState(_gateway?.State ?? ServerConnectionState.Disabled);
            AppLogger.Error("服务器连接测试异常：" + ex.Message, ex, LogSource, category: LogCategory.External);
        }
    }

    /// <summary>失败分类 → 可操作提示；服务端原文只对「服务器可达但拒绝」这类情况附带。</summary>
    private static string DescribeFailure(ServerConnectionProbeResult result)
    {
        string detail = string.IsNullOrWhiteSpace(result.Detail) ? "-" : result.Detail;
        return result.Failure switch
        {
            ServerConnectionProbeFailure.InvalidUrl => L("QC_Test_InvalidUrl"),
            ServerConnectionProbeFailure.MissingCredentials => L("QC_Test_MissingCredentials"),
            ServerConnectionProbeFailure.Timeout => L("QC_Test_Timeout"),
            ServerConnectionProbeFailure.Unauthorized => L("QC_Test_Unauthorized"),
            ServerConnectionProbeFailure.Network => L("QC_Test_Network"),
            ServerConnectionProbeFailure.ServerError => L("QC_Test_ServerErrorFormat", detail),
            _ => L("QC_Test_FailedFormat", detail),
        };
    }

    private async Task SaveAsync()
    {
        string baseUrl = (BaseUrlBox.Text ?? string.Empty).Trim();
        if (baseUrl.Length > 0 && !IsHttpUrl(baseUrl))
        {
            ShowSaveResult(L("QC_Test_InvalidUrl"), success: false);
            SaveButton.SaveButtonState = SaveButtonState.Failed;
            BaseUrlBox.Focus();
            return;
        }

        if (EnabledSwitch.IsChecked == true && baseUrl.Length == 0)
        {
            ShowSaveResult(L("QC_Test_InvalidUrl"), success: false);
            SaveButton.SaveButtonState = SaveButtonState.Failed;
            BaseUrlBox.Focus();
            return;
        }

        SaveButton.SaveButtonState = SaveButtonState.Saving;
        HideSaveResult();
        try
        {
            // 先读盘再定点回写：心跳/重连/设备名等本窗没有的字段保持原值，不因快捷保存被清零
            ServerConnectionSettings current = ConfigManager.Instance.Get<ServerConnectionSettings>();
            current.Enabled = EnabledSwitch.IsChecked == true;
            current.BaseUrl = baseUrl;
            current.HubUrl = ServerConnectionSettings.NormalizeHubUrl(HubUrlBox.Text);
            current.AppKey = (AppKeyBox.Text ?? string.Empty).Trim();
            current.ApiKey = (ApiKeyBox.UnsafePassword ?? string.Empty).Trim();
            string productKey = (ProductKeyBox.Text ?? string.Empty).Trim();
            current.ProductKey = productKey.Length == 0 ? AppBranchIdentity.Current : productKey;

            await ConfigManager.Instance.SetAsync(current);

            // 程序内保存不会触发 ConfigManager 的文件监听；这里主动让网关按新配置重连，
            // 授权阶段保存后设备立即注册上线，签发授权时即可在快速选设备里选到。
            if (_gateway is not null)
            {
                await _gateway.ReconnectAsync();
            }

            SaveButton.SaveButtonState = SaveButtonState.Success;
            ShowSaveResult(L("QC_Save_Success"), success: true);
            RenderGatewayState(_gateway?.State ?? ServerConnectionState.Disabled);
            AppLogger.Info(
                $"快捷服务器连接设置已保存：启用={current.Enabled}，地址={current.BaseUrl}，AppKey={(current.AppKey.Length > 0 ? "已配置" : "空")}。",
                LogSource,
                category: LogCategory.Config);
        }
        catch (Exception ex)
        {
            SaveButton.SaveButtonState = SaveButtonState.Failed;
            ShowSaveResult(L("QC_Save_FailedFormat", ex.Message), success: false);
            AppLogger.Error("保存快捷服务器连接设置失败：" + ex.Message, ex, LogSource, category: LogCategory.Config);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e) => _ = SaveAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    /// <summary>把网关实时状态写进圆点与文案（主题相关画刷取 App 级资源，换肤后自动跟随）。</summary>
    private void RenderGatewayState(ServerConnectionState state)
    {
        // 探测已换到令牌但设备通道没连上（未启用/未保存/Hub 连不通）：说实话比只写「离线」有用，
        // 否则现场看到「测试成功 + 离线」会以为程序自相矛盾。
        bool reachableButChannelDown = _probeReachable && state is not ServerConnectionState.Online;

        StatusText.Text = reachableButChannelDown
            ? L("QC_State_Reachable")
            : state switch
            {
                ServerConnectionState.Online => L("SIP_ServerOnline"),
                ServerConnectionState.Connecting => L("SIP_ServerConnecting"),
                ServerConnectionState.Offline => L("SIP_ServerOffline"),
                _ => L("SIP_ServerDisabled"),
            };

        StatusDot.Fill = FindBrush((reachableButChannelDown, state) switch
        {
            (_, ServerConnectionState.Online) => "SuccessBrush",
            (true, _) => "WarningBrush",
            (_, ServerConnectionState.Connecting or ServerConnectionState.Offline) => "WarningBrush",
            _ => "SecondaryTextBrush",
        });
    }

    private void ShowTestResult(string text, bool success) => ShowResult(TestResultText, text, success);

    private void HideTestResult()
    {
        TestResultText.Text = string.Empty;
        TestResultText.Visibility = Visibility.Collapsed;
    }

    private void ShowSaveResult(string text, bool success) => ShowResult(SaveResultText, text, success);

    private void HideSaveResult()
    {
        SaveResultText.Text = string.Empty;
        SaveResultText.Visibility = Visibility.Collapsed;
    }

    private static void ShowResult(TextBlock target, string text, bool success)
    {
        target.Text = text;
        target.Foreground = FindBrush(success ? "SuccessBrush" : "DangerBrush");
        target.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static System.Windows.Media.Brush FindBrush(string key) =>
        System.Windows.Application.Current?.TryFindResource(key) as System.Windows.Media.Brush
        ?? System.Windows.Media.Brushes.Gray;

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string DeriveHub(string baseUrl)
    {
        if (!IsHttpUrl(baseUrl))
        {
            return string.Empty;
        }

        return new Uri(new Uri(baseUrl.Trim()), HubPath).ToString();
    }

    /// <summary>Hub 地址是否仍指向旧服务地址（同源即视为可随服务地址重算；自定义 Hub 保留不动）。</summary>
    private static bool HubMatchesBase(string hub, string baseUrl)
    {
        if (!Uri.TryCreate((hub ?? string.Empty).Trim(), UriKind.Absolute, out Uri? hubUri))
        {
            return true;
        }

        if (!IsHttpUrl(baseUrl))
        {
            return false;
        }

        Uri baseUri = new(baseUrl.Trim());
        return string.Equals(
            hubUri.GetLeftPart(UriPartial.Authority),
            baseUri.GetLeftPart(UriPartial.Authority),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 卡片拖动（与授权窗同构）：无边框窗口整卡可拖；
    /// 起点落在输入框/按钮上时跳过，否则会吃掉选中文字与点击。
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
            if (source is System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.ButtonBase
                or HandyControl.Controls.PasswordBox)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private static string L(string key) => LanguageManager.Instance[key];

    private static string L(string key, params object[] args) =>
        args.Length == 0 ? L(key) : string.Format(LanguageManager.Instance[key], args);

    /// <summary>BCL 观察器薄适配：回调统一回 UI 线程（与授权窗同一写法，避免 ReactiveUI 扩展歧义）。</summary>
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
            AppLogger.Error("快捷服务器设置窗观察器异常：" + error.Message, error, LogSource, category: LogCategory.External);

        public void OnCompleted()
        {
            // 状态流不会完流（进程存活期内始终有效）
        }
    }
}
