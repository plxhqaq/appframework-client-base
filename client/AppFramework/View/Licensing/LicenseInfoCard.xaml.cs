using System.ComponentModel;
using System.Globalization;
using System.Windows;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Services.Licensing;
using AppFramework.UI.Notifications;

namespace AppFramework.View.Licensing;

/// <summary>
/// 「关于」页的授权信息卡片：**只读**展示当前判定结论与六项明细，并提供「授权码设置」与「刷新」两个动作。
/// <para>
/// 本卡不显示机器码、不提供离线码录入，现场要录入或换码一律点「授权码设置」打开
/// <see cref="LicenseActivationWindow"/>（设置模式，可正常关闭）。
/// </para>
/// <para>
/// 本控件与所在目录在 <c>LicenseGuard=false</c> 时被 csproj 整目录排除（不参与编译），
/// 所以内部不写 <c>#if</c>；宿主 <c>VersionUpdateView</c> 侧用条件编译决定是否挂载本卡片。
/// </para>
/// </summary>
public partial class LicenseInfoCard : System.Windows.Controls.UserControl
{
    private const string LogSource = "License";

    /// <summary>无值占位：与设置页其他卡片的「—」保持同一写法。</summary>
    private const string Dash = "—";

    private readonly ILicenseService _license;
    private IDisposable? _subscription;
    private bool _busy;

    public LicenseInfoCard(ILicenseService license)
    {
        _license = license ?? throw new ArgumentNullException(nameof(license));
        InitializeComponent();

        RefreshButton.Click += async (_, _) => await RefreshAsync();
        SettingsButton.Click += (_, _) => OpenSettings();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Loaded/Unloaded 会随页面切来切去反复触发：订阅必须幂等，否则切走再回来就再也不更新了
        if (_subscription is null)
        {
            _subscription = _license.ObserveState().Subscribe(new ObserverAdapter<LicenseState>(Render));
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        }

        // 先用已存判定占位（进页不白屏），紧接着本地重算覆盖（可能刚换过语言）。
        Render(_license.State);

        // 进页一律本地重算一次（只读缓存，不联网）：
        // LicenseState.Message 是判定当时按那时语言拼好的字符串，而语言可能在页面不可见时就被切走，
        // 直接 Render 已存的 state 会停在旧语言（现象：切语言后进关于页仍显示旧语言，点「刷新」才变）。
        // 在线复检仍只走监控服务的周期复检与「刷新」按钮，进页不联网（否则每次打开关于页都要白等一次 5 秒超时）。
        await RefreshLocalAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 离开视觉树即退订，避免旧实例被状态流与语言事件长期持有
        _subscription?.Dispose();
        _subscription = null;
        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
    }

    /// <summary>语言切换后重算一次（判定文案由服务层按当前语言拼好，不重算就会停在旧语言）。</summary>
    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        _ = RefreshLocalAsync();
    }

    /// <summary>只读本地证据重算（不联网）：供切语言/首次开卡使用。</summary>
    private async Task RefreshLocalAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            Render(await _license.EvaluateLocalAsync());
        }
        catch (Exception ex)
        {
            AppLogger.Error("本地重算软件授权状态失败：" + ex.Message, ex, LogSource, category: LogCategory.Security);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>「刷新」= 联网复检：拿服务端权威判定并刷新卡片。</summary>
    private async Task RefreshAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            Render(await _license.RefreshAsync());
            NotificationManager.Success(L("LIC_Card_Refreshed"));
        }
        catch (Exception ex)
        {
            AppLogger.Error("手动复检软件授权失败：" + ex.Message, ex, LogSource, category: LogCategory.Security);
            NotificationManager.Error(L("LIC_Card_RefreshedFailed"));
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>
    /// 打开「授权码设置」窗：<see cref="LicenseActivationMode.Settings"/> 形态（可正常关闭、左按钮为「关闭」、非置顶）。
    /// Owner 取当前窗口，保证模态窗居中且跟随主窗最小化。
    /// </summary>
    private void OpenSettings()
    {
        try
        {
            var window = new LicenseActivationWindow(_license, LicenseActivationMode.Settings);
            if (System.Windows.Window.GetWindow(this) is { } owner && !ReferenceEquals(owner, window))
            {
                window.Owner = owner;
            }

            window.ShowDialog();
        }
        catch (Exception ex)
        {
            AppLogger.Error("打开授权码设置窗失败：" + ex.Message, ex, LogSource, category: LogCategory.Security);
            NotificationManager.Error(L("LIC_Card_RefreshedFailed"));
        }
    }

    /// <summary>把判定结果写到卡片上（只在 UI 线程调用）。</summary>
    private void Render(LicenseState state)
    {
        // 非授权版本（服务端未启用授权管理 / 本构建未内置公钥）：整卡不占位。
        // 这类环境下没有“授权”可言，再摆一行「未启用」只是噪音。
        Root.Visibility = state.Status == LicenseGuardStatus.Unmanaged ? Visibility.Collapsed : Visibility.Visible;

        VerdictText.Text = state.Message ?? string.Empty;
        StatusText.Text = StatusTextOf(state.Status);
        OriginText.Text = OriginTextOf(state.Origin);
        KindText.Text = state.Kind switch
        {
            LicenseKind.Trial => L("LIC_Kind_Trial"),
            LicenseKind.Official => L("LIC_Kind_Official"),
            _ => Dash,
        };
        ExpireText.Text = state.NotAfter is { } notAfter
            ? notAfter.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)
            : Dash;
        RemainingText.Text = state.Status is LicenseGuardStatus.Active
                or LicenseGuardStatus.ExpiringSoon
                or LicenseGuardStatus.GracePeriod
            ? state.RemainingDays.ToString(CultureInfo.CurrentCulture)
            : Dash;
        LicenseNoText.Text = string.IsNullOrWhiteSpace(state.LicenseNo) ? Dash : state.LicenseNo;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshButton.IsEnabled = !busy;
        SettingsButton.IsEnabled = !busy;
    }

    private static string StatusTextOf(LicenseGuardStatus status) => status switch
    {
        LicenseGuardStatus.Active => L("LIC_Status_Active"),
        LicenseGuardStatus.ExpiringSoon => L("LIC_Status_ExpiringSoon"),
        LicenseGuardStatus.GracePeriod => L("LIC_Status_GracePeriod"),
        LicenseGuardStatus.Locked => L("LIC_Status_Locked"),
        LicenseGuardStatus.Unmanaged => L("LIC_Status_Unmanaged"),
        _ => Dash,
    };

    private static string OriginTextOf(LicenseOrigin origin) => origin switch
    {
        LicenseOrigin.Online => L("LIC_Origin_Online"),
        LicenseOrigin.OfflineCode => L("LIC_Origin_Offline"),
        _ => L("LIC_Origin_None"),
    };

    private static string L(string key) => LanguageManager.Instance[key];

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
            AppLogger.Error("软件授权信息卡观察器异常：" + error.Message, error, LogSource, category: LogCategory.Security);

        public void OnCompleted()
        {
            // 状态流不会完流（进程存活期内始终有效）
        }
    }
}
