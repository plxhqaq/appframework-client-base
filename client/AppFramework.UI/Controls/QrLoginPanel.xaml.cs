using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 扫码登录展示面板（纯表现层）：二维码位图 + 顶部提示 + 底部剩余时间 + 过期遮罩（刷新按钮）。
    /// 不含任何业务/网络逻辑，全部状态经依赖属性由宿主（登录页 / 权限解锁弹窗）驱动，两处复用同一控件。
    /// </summary>
    public partial class QrLoginPanel : UserControl
    {
        public QrLoginPanel()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 刷新按钮点击事件（不依赖命令绑定，供无 VM 的命令式宿主——权限解锁弹窗——订阅）。
        /// 与 <see cref="RefreshCommand"/> 并存：绑定命令的宿主（登录页 VM）走命令，本事件对宿主为可选附加信号。</summary>
        public event EventHandler? RefreshRequested;

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshRequested?.Invoke(this, EventArgs.Empty);
        }

        #region QrImage

        public static readonly DependencyProperty QrImageProperty = DependencyProperty.Register(
            nameof(QrImage), typeof(ImageSource), typeof(QrLoginPanel), new PropertyMetadata(null));

        /// <summary>二维码位图（宿主用 QRCodeHelper.Generate 生成后注入）。</summary>
        public ImageSource? QrImage
        {
            get { return (ImageSource?)GetValue(QrImageProperty); }
            set { SetValue(QrImageProperty, value); }
        }

        #endregion

        #region RemainingText

        public static readonly DependencyProperty RemainingTextProperty = DependencyProperty.Register(
            nameof(RemainingText), typeof(string), typeof(QrLoginPanel), new PropertyMetadata(string.Empty));

        /// <summary>底部剩余时间/状态文本。</summary>
        public string RemainingText
        {
            get { return (string)GetValue(RemainingTextProperty); }
            set { SetValue(RemainingTextProperty, value); }
        }

        #endregion

        #region IsExpired

        public static readonly DependencyProperty IsExpiredProperty = DependencyProperty.Register(
            nameof(IsExpired), typeof(bool), typeof(QrLoginPanel), new PropertyMetadata(false));

        /// <summary>是否已过期（控制过期遮罩显隐）。</summary>
        public bool IsExpired
        {
            get { return (bool)GetValue(IsExpiredProperty); }
            set { SetValue(IsExpiredProperty, value); }
        }

        #endregion

        #region RefreshCommand

        public static readonly DependencyProperty RefreshCommandProperty = DependencyProperty.Register(
            nameof(RefreshCommand), typeof(ICommand), typeof(QrLoginPanel), new PropertyMetadata(null));

        /// <summary>过期遮罩上的「刷新二维码」命令。</summary>
        public ICommand? RefreshCommand
        {
            get { return (ICommand?)GetValue(RefreshCommandProperty); }
            set { SetValue(RefreshCommandProperty, value); }
        }

        #endregion

        #region HintText

        public static readonly DependencyProperty HintTextProperty = DependencyProperty.Register(
            nameof(HintText), typeof(string), typeof(QrLoginPanel), new PropertyMetadata(string.Empty));

        /// <summary>顶部扫码提示文案。</summary>
        public string HintText
        {
            get { return (string)GetValue(HintTextProperty); }
            set { SetValue(HintTextProperty, value); }
        }

        #endregion

        #region ExpiredText

        public static readonly DependencyProperty ExpiredTextProperty = DependencyProperty.Register(
            nameof(ExpiredText), typeof(string), typeof(QrLoginPanel), new PropertyMetadata(string.Empty));

        /// <summary>过期遮罩上的「已过期」文案。</summary>
        public string ExpiredText
        {
            get { return (string)GetValue(ExpiredTextProperty); }
            set { SetValue(ExpiredTextProperty, value); }
        }

        #endregion

        #region RefreshText

        public static readonly DependencyProperty RefreshTextProperty = DependencyProperty.Register(
            nameof(RefreshText), typeof(string), typeof(QrLoginPanel), new PropertyMetadata(string.Empty));

        /// <summary>刷新按钮文案。</summary>
        public string RefreshText
        {
            get { return (string)GetValue(RefreshTextProperty); }
            set { SetValue(RefreshTextProperty, value); }
        }

        #endregion
    }
}
