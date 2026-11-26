using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Resources.StyleManager;
using AppFramework.UI.Notifications;
using HandyControl.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 居中提示弹窗：与系统自带对话框同形的轻量提示，大小适中，只承载 标题 + 正文 + 确定/取消，
    /// 不闪烁、不涉及权限解锁（那些属于独立的 <see cref="PermissionUnlockWindow"/>）。
    /// 阻塞与否由 <see cref="NotificationManager"/> 决定（<c>ShowDialog</c> / <c>Show</c>），本类只负责呈现与交互。
    /// </summary>
    public partial class CenteredNoticeWindow : AntWindow
    {
        private readonly CenteredNoticeOptions _options;
        private DispatcherTimer? _autoCloseTimer;

        /// <summary>用户操作结果（供阻塞调用方读取）</summary>
        public CenteredNoticeResult Result { get; private set; } = CenteredNoticeResult.None;

        public CenteredNoticeWindow(CenteredNoticeOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            _options = options;

            InitializeComponent();
            ApplyOptions();

            if (Application.Current?.MainWindow is { } main && !ReferenceEquals(main, this))
            {
                Owner = main;
            }

            // 打开淡入由基类 AntWindow 统一承载（OnContentRendered），此处不再重复，避免二次闪烁

            if (_options.AutoClose is { } autoClose)
            {
                StartAutoClose(autoClose);
            }
        }

        /// <summary>去重续期：同键弹窗已在屏时只更新正文，不叠加第二个窗。</summary>
        public void RenewMessage(string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                MessageText.Text = message;
            }
        }

        private void ApplyOptions()
        {
            TitleText.Text = string.IsNullOrWhiteSpace(_options.Title)
                ? DefaultTitleForLevel(_options.Level)
                : _options.Title;
            TitleText.Foreground = TitleBrushForLevel(_options.Level);
            MessageText.Text = _options.Message;

            CancelButton.Visibility = _options.Buttons == NoticeButtons.OkCancel
                ? Visibility.Visible
                : Visibility.Collapsed;
            OkButton.Content = LanguageManager.Instance["NU_Btn_Ok"];
            CancelButton.Content = LanguageManager.Instance["NU_Btn_Cancel"];
        }

        private static string DefaultTitleForLevel(AppMessageLevel level) => level switch
        {
            AppMessageLevel.Error => LanguageManager.Instance["NU_Title_Error"],
            AppMessageLevel.Warning => LanguageManager.Instance["NU_Title_Warning"],
            _ => LanguageManager.Instance["NU_Title_Info"],
        };

        private static Brush TitleBrushForLevel(AppMessageLevel level) => level switch
        {
            AppMessageLevel.Error => new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F)),
            AppMessageLevel.Warning => new SolidColorBrush(Color.FromRgb(0xEF, 0x6C, 0x00)),
            _ => Brushes.DimGray,
        };

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            Result = CenteredNoticeResult.Ok;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Result = CenteredNoticeResult.Cancel;
            Close();
        }

        private void StartAutoClose(TimeSpan after)
        {
            _autoCloseTimer = new DispatcherTimer { Interval = after };
            _autoCloseTimer.Tick += (_, _) =>
            {
                _autoCloseTimer?.Stop();
                Close();
            };
            _autoCloseTimer.Start();
        }

        protected override void OnClosed(EventArgs e)
        {
            _autoCloseTimer?.Stop();
            base.OnClosed(e);
        }
    }
}
