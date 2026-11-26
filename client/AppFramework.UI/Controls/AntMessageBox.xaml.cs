using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 自研确认/提示对话框（基于 <see cref="AntWindow"/>），用于替代 <c>HandyControl.Controls.MessageBox</c>。
    /// 通过静态 <see cref="Show(string, string, MessageBoxButton, MessageBoxImage)"/> 家族以阻塞方式呈现，
    /// 返回 <see cref="MessageBoxResult"/>，与系统/hc MessageBox 调用形态兼容，可就近替换。
    /// <para>
    /// 与 <see cref="CenteredNoticeWindow"/>（Growl/顶部通道之外的“系统提示”形态）不同，本类专门承载
    /// 需要用户“确认/取消/是/否”决策的模态对话框；单一方向的消息仍走 <c>AppMessage</c>。
    /// </para>
    /// <para>
    /// 按 <see cref="MessageBoxImage"/> 在正文左侧呈现类型图标：错误=红、警告=黄、信息/提示/疑问=蓝；
    /// <see cref="MessageBoxImage.None"/> 也按“信息”呈现（常见调用点不传 image，避免退回纯文字观感）。
    /// </para>
    /// </summary>
    public partial class AntMessageBox : AntWindow
    {
        /// <summary>用户操作结果（关闭后由静态 Show 读取）</summary>
        public MessageBoxResult Result { get; private set; }

        private AntMessageBox(string message, string? caption, MessageBoxButton button, MessageBoxImage image)
        {
            InitializeComponent();

            Title = string.IsNullOrWhiteSpace(caption)
                ? LanguageManager.Instance["NU_Title_Info"]
                : caption;
            MessageText.Text = message ?? string.Empty;
            ApplyIcon(image);

            // 按按钮组合显隐，并把“确认/取消”的键盘语义（回车/ESC）挂到对应按钮
            YesButton.Visibility = button is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel
                ? Visibility.Visible : Visibility.Collapsed;
            NoButton.Visibility = button is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel
                ? Visibility.Visible : Visibility.Collapsed;
            OkButton.Visibility = button is MessageBoxButton.OK or MessageBoxButton.OKCancel
                ? Visibility.Visible : Visibility.Collapsed;
            CancelButton.Visibility = button is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel
                ? Visibility.Visible : Visibility.Collapsed;

            YesButton.Content = LanguageManager.Instance["NU_Btn_Yes"];
            NoButton.Content = LanguageManager.Instance["NU_Btn_No"];
            OkButton.Content = LanguageManager.Instance["NU_Btn_Ok"];
            CancelButton.Content = LanguageManager.Instance["NU_Btn_Cancel"];

            // 种子结果：直接关窗（X / ESC 走 IsCancel 按钮之外的兜底）时的返回值，按按钮组合给“否定”语义
            Result = button switch
            {
                MessageBoxButton.OK => MessageBoxResult.OK,
                MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
                MessageBoxButton.YesNo => MessageBoxResult.No,
                MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
                _ => MessageBoxResult.None,
            };

            // 回车=主确认键，ESC=否定键（缺否定按钮时映射到对应的 No/OK）
            switch (button)
            {
                case MessageBoxButton.OK:
                    OkButton.IsDefault = true;
                    OkButton.IsCancel = true;
                    break;
                case MessageBoxButton.OKCancel:
                    OkButton.IsDefault = true;
                    CancelButton.IsCancel = true;
                    break;
                case MessageBoxButton.YesNo:
                    YesButton.IsDefault = true;
                    NoButton.IsCancel = true;
                    break;
                case MessageBoxButton.YesNoCancel:
                    YesButton.IsDefault = true;
                    CancelButton.IsCancel = true;
                    break;
            }

            if (Application.Current?.MainWindow is { } main && main.IsVisible && !ReferenceEquals(main, this))
            {
                Owner = main;
            }
            else
            {
                // 无可用主窗体（启动/崩溃兜底路径）：居中于屏幕
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        /// <summary>
        /// 按 MessageBoxImage 配置类型图标：错误=红(\ue6d2)、警告=黄(\ue6ce)、信息/提示/疑问=蓝(\ue6cd)。
        /// 码位来自 AppFramework.Resources/Icon/iconfont.ttf；颜色取语义画刷，换肤（含暗色主题）时自动跟随。
        /// None 归入“信息”：多数调用点不传 image，若隐藏图标会恢复到旧的无图标观感。
        /// </summary>
        private void ApplyIcon(MessageBoxImage image)
        {
            (string glyph, string brushKey) = image switch
            {
                MessageBoxImage.Error => ("\ue6d2", "DangerBrush"),
                MessageBoxImage.Warning => ("\ue6ce", "WarningBrush"),
                _ => ("\ue6cd", "InfoBrush"),
            };

            IconText.Text = glyph;
            IconText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        private void YesButton_Click(object sender, RoutedEventArgs e) => Finish(MessageBoxResult.Yes);

        private void NoButton_Click(object sender, RoutedEventArgs e) => Finish(MessageBoxResult.No);

        private void OkButton_Click(object sender, RoutedEventArgs e) => Finish(MessageBoxResult.OK);

        private void CancelButton_Click(object sender, RoutedEventArgs e) => Finish(MessageBoxResult.Cancel);

        private void Finish(MessageBoxResult result)
        {
            Result = result;
            Close();
        }

        /// <summary>带标题与按钮组合的确认/提示对话框（阻塞返回用户选择）。</summary>
        public static MessageBoxResult Show(
            string message,
            string? caption,
            MessageBoxButton button = MessageBoxButton.OK,
            MessageBoxImage image = MessageBoxImage.None)
        {
            // 对话框须在主线程以模态呈现；从后台回调调用时 marshal 到 UI 线程并同步等待结果
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => ShowCore(message, caption, button, image));
            }

            return ShowCore(message, caption, button, image);
        }

        /// <summary>仅正文（默认“提示”标题 + 单个确定按钮）。</summary>
        public static MessageBoxResult Show(string message) => Show(message, null, MessageBoxButton.OK);

        private static MessageBoxResult ShowCore(string message, string? caption, MessageBoxButton button, MessageBoxImage image)
        {
            var box = new AntMessageBox(message, caption, button, image);
            box.ShowDialog();
            return box.Result;
        }
    }
}
