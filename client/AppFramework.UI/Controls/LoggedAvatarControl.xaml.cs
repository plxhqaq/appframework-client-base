using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// LoggedAvatarControl.xaml 的交互逻辑
    /// </summary>
    public partial class LoggedAvatarControl : UserControl
    {
        public LoggedAvatarControl()
        {
            InitializeComponent();
        }

        #region 依赖属性定义

        public static readonly DependencyProperty AvatarProperty = DependencyProperty.Register(
            "Avatar", typeof(string), typeof(LoggedAvatarControl), new PropertyMetadata(null, OnAvatarChanged));

        public static readonly DependencyProperty CurrentUserNameProperty = DependencyProperty.Register(
            "CurrentUserName", typeof(string), typeof(LoggedAvatarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty CurrentUserRoleProperty = DependencyProperty.Register(
            "CurrentUserRole", typeof(string), typeof(LoggedAvatarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty IsLoggedInProperty = DependencyProperty.Register(
            "IsLoggedIn", typeof(bool), typeof(LoggedAvatarControl), new PropertyMetadata(false, OnIsLoggedInChanged));

        public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
            "Command", typeof(ICommand), typeof(LoggedAvatarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.Register(
            "CommandParameter", typeof(object), typeof(LoggedAvatarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty AvatarIdProperty = DependencyProperty.Register(
            "AvatarId", typeof(string), typeof(LoggedAvatarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty IsGravatarProperty = DependencyProperty.Register(
            "IsGravatar", typeof(bool), typeof(LoggedAvatarControl), new PropertyMetadata(false));

        public static readonly DependencyProperty IsAllowClickProperty = DependencyProperty.Register(
            "IsAllowClick", typeof(bool), typeof(LoggedAvatarControl), new PropertyMetadata(true, OnIsAllowClickChanged));

        private static void OnIsAllowClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            // 头像点击按钮由 AvatarControl 自行控制，此处无需处理。
        }

        #endregion

        #region 属性访问器

        public string Avatar
        {
            get { return (string)GetValue(AvatarProperty); }
            set { SetValue(AvatarProperty, value); }
        }

        public string CurrentUserName
        {
            get { return (string)GetValue(CurrentUserNameProperty); }
            set { SetValue(CurrentUserNameProperty, value); }
        }

        public string CurrentUserRole
        {
            get { return (string)GetValue(CurrentUserRoleProperty); }
            set { SetValue(CurrentUserRoleProperty, value); }
        }

        public bool IsLoggedIn
        {
            get { return (bool)GetValue(IsLoggedInProperty); }
            set { SetValue(IsLoggedInProperty, value); }
        }

        public bool IsAllowClick
        {
            get { return (bool)GetValue(IsAllowClickProperty); }
            set { SetValue(IsAllowClickProperty, value); }
        }

        public ICommand Command
        {
            get { return (ICommand)GetValue(CommandProperty); }
            set { SetValue(CommandProperty, value); }
        }

        public object CommandParameter
        {
            get { return GetValue(CommandParameterProperty); }
            set { SetValue(CommandParameterProperty, value); }
        }

        public string AvatarId
        {
            get { return (string)GetValue(AvatarIdProperty); }
            private set { SetValue(AvatarIdProperty, value); }
        }

        #endregion

        #region 事件定义

        public event EventHandler? Click;

        protected virtual void OnClick(EventArgs e)
        {
            Click?.Invoke(this, e);
        }

        #endregion

        #region 辅助方法

        private static void OnAvatarChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LoggedAvatarControl control)
            {
                control.UpdateLoggedInInfoVisibility();
            }
        }

        private static void OnIsLoggedInChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LoggedAvatarControl control)
            {
                control.UpdateLoggedInInfoVisibility();
            }
        }

        private void UpdateLoggedInInfoVisibility()
        {
            // 头像显示由 AvatarControl 控制，这里仅控制右侧信息面板的可见性
            LoggedInInfoPanel.Visibility = IsLoggedIn ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion
    }
}