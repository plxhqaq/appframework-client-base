using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 头像显示模式
    /// </summary>
    public enum AvatarDisplayMode
    {
        /// <summary>
        /// 圆形显示
        /// </summary>
        Circle,
        /// <summary>
        /// 矩形显示
        /// </summary>
        Rectangle
    }
    /// <summary>
    /// 可复用头像控件：支持未登录图标、自定义图片与 Gravatar。
    /// </summary>
    public partial class AvatarControl : UserControl
    {
        public AvatarControl()
        {
            InitializeComponent();
            Loaded += AvatarControl_Loaded;
        }

        private void AvatarControl_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateDisplayMode();
            UpdateCornerRadius();
        }

        #region 依赖属性定义

        public static readonly DependencyProperty AvatarProperty = DependencyProperty.Register(
            "Avatar", typeof(string), typeof(AvatarControl), new PropertyMetadata(null, OnAvatarChanged));

        public static readonly DependencyProperty IsLoggedInProperty = DependencyProperty.Register(
            "IsLoggedIn", typeof(bool), typeof(AvatarControl), new PropertyMetadata(false, OnIsLoggedInChanged));

        public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
            "Command", typeof(ICommand), typeof(AvatarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.Register(
            "CommandParameter", typeof(object), typeof(AvatarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty IsAllowClickProperty = DependencyProperty.Register(
            "IsAllowClick", typeof(bool), typeof(AvatarControl), new PropertyMetadata(true, OnIsAllowClickChanged));

        public static readonly DependencyProperty AvatarIdProperty = DependencyProperty.Register(
            "AvatarId", typeof(string), typeof(AvatarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty DisplayModeProperty = DependencyProperty.Register(
            "DisplayMode", typeof(AvatarDisplayMode), typeof(AvatarControl), new PropertyMetadata(AvatarDisplayMode.Circle, OnDisplayModeChanged));

        public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
            "CornerRadius", typeof(CornerRadius), typeof(AvatarControl), new PropertyMetadata(new CornerRadius(0), OnCornerRadiusChanged));

        private static void OnIsAllowClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AvatarControl control)
            {
                control.UserLoginSettingButton.Visibility = control.IsAllowClick ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private static void OnDisplayModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AvatarControl control)
            {
                control.UpdateDisplayMode();
            }
        }

        private static void OnCornerRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AvatarControl control)
            {
                control.UpdateCornerRadius();
            }
        }

        #endregion

        #region 属性访问器

        public string Avatar
        {
            get { return (string)GetValue(AvatarProperty); }
            set { SetValue(AvatarProperty, value); }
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

        public AvatarDisplayMode DisplayMode
        {
            get { return (AvatarDisplayMode)GetValue(DisplayModeProperty); }
            set { SetValue(DisplayModeProperty, value); }
        }

        public CornerRadius CornerRadius
        {
            get { return (CornerRadius)GetValue(CornerRadiusProperty); }
            set { SetValue(CornerRadiusProperty, value); }
        }

        #endregion

        #region 辅助方法

        private static void OnAvatarChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AvatarControl control)
            {
                control.UpdateAvatarDisplay();
            }
        }

        private static void OnIsLoggedInChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AvatarControl control)
            {
                control.UpdateAvatarDisplay();
            }
        }

        private void UpdateAvatarDisplay()
        {
            if (!IsLoggedIn)
            {
                // 未登录状态：显示默认图标，隐藏其他内容
                SetAvatarState(isLoggedIn: false, isGravatarAvailable: false, isCustomAvatarAvailable: false);
                return;
            }

            string avatarValue = Avatar;
            if (string.IsNullOrEmpty(avatarValue))
            {
                AvatarId = Guid.Empty.ToString();
                SetAvatarState(isLoggedIn: true, isGravatarAvailable: false, isCustomAvatarAvailable: false);
                return;
            }

            if (Guid.TryParse(avatarValue, out Guid guid))
            {
                AvatarId = avatarValue;
                if (guid.Equals(Guid.Empty))
                {
                    SetAvatarState(true, false, false);
                }
                else
                {
                    SetAvatarState(true, true, false);
                }
            }
            else
            {
                try
                {
                    bool isPathValid = false;
                    string processedPath = avatarValue;
                    bool isGifAvatar = false;

                    if (avatarValue.StartsWith("pack://application:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Uri.IsWellFormedUriString(avatarValue, UriKind.Absolute))
                        {
                            processedPath = avatarValue;
                            isPathValid = true;
                        }
                    }
                    else if (Uri.IsWellFormedUriString(avatarValue, UriKind.Absolute))
                    {
                        var uri = new Uri(avatarValue);
                        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFtp || uri.Scheme == Uri.UriSchemeFtps)
                        {
                            processedPath = avatarValue;
                            isPathValid = true;
                        }
                    }
                    else
                    {
                        string filePath = avatarValue;
                        if (!Path.IsPathRooted(filePath))
                        {
                            string appDir = AppDomain.CurrentDomain.BaseDirectory;
                            filePath = Path.Combine(appDir, filePath);
                        }

                        if (File.Exists(filePath))
                        {
                            processedPath = filePath;
                            isPathValid = true;
                        }
                    }

                    if (isPathValid)
                    {
                        // 检测是否为GIF格式
                        if (processedPath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                        {
                            GifAvatarMediaElement.Source = new Uri(processedPath, UriKind.Absolute);
                            GifAvatarMediaElement.Play();
                            isGifAvatar = true;
                        }
                        else
                        {
                            var bitmap = new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.UriSource = new Uri(processedPath, UriKind.Absolute);
                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                            bitmap.EndInit();
                            CustomAvatarImage.Source = bitmap;
                        }

                        SetAvatarState(true, false, true, isGifAvatar);
                    }
                    else
                    {
                        SetAvatarState(true, false, false);
                    }
                }
                catch
                {
                    SetAvatarState(true, false, false);
                }
            }
        }

        private void SetAvatarState(bool isLoggedIn, bool isGravatarAvailable, bool isCustomAvatarAvailable, bool isGifAvatar = false)
        {
            UserLoginSettingButton.Visibility = IsAllowClick ? Visibility.Visible : Visibility.Hidden;

            // 首先隐藏所有头像控件
            LoggedOutIcon.Visibility = Visibility.Collapsed;
            CustomAvatarImage.Visibility = Visibility.Collapsed;
            GravatarAvatar.Visibility = Visibility.Collapsed;
            GifAvatarMediaElement.Visibility = Visibility.Collapsed;

            if (!isLoggedIn)
            {
                LoggedOutIcon.Visibility = Visibility.Visible;
            }
            else
            {
                if (isGifAvatar)
                {
                    // 显示GIF头像
                    GifAvatarMediaElement.Visibility = Visibility.Visible;
                }
                else if (isCustomAvatarAvailable)
                {
                    CustomAvatarImage.Visibility = Visibility.Visible;
                }
                else if (isGravatarAvailable)
                {
                    GravatarAvatar.Visibility = Visibility.Visible;
                }
                else
                {
                    LoggedOutIcon.Visibility = Visibility.Visible;
                }
            }
        }

        private void GifAvatarMediaElement_MediaEnded(object sender, RoutedEventArgs e)
        {
            // 循环播放GIF
            if (sender is MediaElement mediaElement)
            {
                mediaElement.Position = TimeSpan.FromMilliseconds(1);
            }
        }

        private void UpdateDisplayMode()
        {
            if (AvatarBorder != null)
            {
                switch (DisplayMode)
                {
                    case AvatarDisplayMode.Circle:
                        AvatarBorder.Style = (Style)FindResource("BorderCircularClip");
                        AvatarBorder.CornerRadius = new CornerRadius(100);
                        break;
                    case AvatarDisplayMode.Rectangle:
                        AvatarBorder.Style = (Style)FindResource("BorderClip");
                        AvatarBorder.CornerRadius = CornerRadius;
                        break;
                }
            }
        }

        private void UpdateCornerRadius()
        {
            if (AvatarBorder != null && DisplayMode == AvatarDisplayMode.Rectangle)
            {
                AvatarBorder.CornerRadius = CornerRadius;
            }
        }

        #endregion
    }
}