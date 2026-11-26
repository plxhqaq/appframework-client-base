using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using AppFramework.Core.Internationalization;
using AppFramework.ViewModels.SysUser;
using ReactiveUI;

namespace AppFramework.View.SysUser
{
    /// <summary>
    /// LoginView.xaml 的交互逻辑。
    /// 主体为分段页签（账号密码（已并入无密码登录）/ 单次密钥 / 扫描二维码）；页签内容经 SelectedContent 懒实例化，
    /// 故 VM 绑定一律走 XAML（<see cref="FrameworkElement.DataContext"/> 置为 VM），不再用 ReactiveUI 具名元素绑定
    /// （具名绑定会绑到被换掉的旧实例上）。单次密钥 / 扫码两页仅服务器在线时加入；离线只剩账号密码一页时隐藏页签条。
    /// </summary>
    public partial class LoginView : AppFramework.UI.Controls.AntWindow, IViewFor<LoginViewModel>
    {
        private LoginViewModel? _loginViewModel;
        public LoginViewModel? ViewModel { get => _loginViewModel; set => _loginViewModel = value; }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as LoginViewModel; }

        public LoginView(LoginViewModel loginViewModel)
        {
            InitializeComponent();
            ViewModel = loginViewModel;
            // 页签内容懒实例化 + 切页会重建视觉树：以 DataContext 承载 VM，让 XAML 绑定在每次实例化时自动重挂。
            DataContext = loginViewModel;
            MainShowTitle.Text = LanguageManager.Instance["LIV_LoginTitle"];
            LoginButton.Content = LanguageManager.Instance["LIV_LoginButtonText"];

            // 窗体关闭时释放 VM 对单例登录服务的订阅（含扫码定时器/等待），避免泄漏
            Closed += (_, _) => (ViewModel as IDisposable)?.Dispose();

            // 服务器在线状态驱动「单次密钥 / 扫码」两页签的增删（离线与现状一样隐藏）。
            loginViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ApplyServerTabVisibility(loginViewModel.IsSingleLoginVisible);

            // 进入扫码页签即起码并后台等待审批；离开即停码、取消等待。
            LoginTabs.SelectionChanged += LoginTabs_SelectionChanged;
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            // 抽屉显隐/动画由自研 AntDrawer 依据 IsOpen（XAML 双向绑定）自管理，AdornerLayer 浮层不影响
            // SizeToContent，故此处不再需要布局可见性 workaround；只剩页签增删一处需代码联动。
            if (e.PropertyName != nameof(LoginViewModel.IsSingleLoginVisible))
            {
                return;
            }

            // 下面分支要动 UIElement（LoginTabs.Items）：本轮修掉的登录链故障正是
            // 「后台线程 raise 状态变更 → UI 订阅者跳线程崩溃」，这里兜一道编组（已在 UI 线程则直接执行）。
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnViewModelPropertyChanged(sender, e)));
                return;
            }

            if (ViewModel is not null)
            {
                ApplyServerTabVisibility(ViewModel.IsSingleLoginVisible);
            }
        }

        /// <summary>按服务器在线状态增删「单次密钥 / 扫码」页签；离线时收回账号密码页并停码。</summary>
        private void ApplyServerTabVisibility(bool serverOnline)
        {
            if (serverOnline)
            {
                if (!LoginTabs.Items.Contains(SingleKeyTab))
                {
                    LoginTabs.Items.Add(SingleKeyTab);
                }
                if (!LoginTabs.Items.Contains(QrTab))
                {
                    LoginTabs.Items.Add(QrTab);
                }
                LoginTabs.ShowTabStrip = true;
            }
            else
            {
                bool qrWasSelected = ReferenceEquals(LoginTabs.SelectedItem, QrTab);
                if (LoginTabs.Items.Contains(QrTab))
                {
                    LoginTabs.Items.Remove(QrTab);
                }
                if (LoginTabs.Items.Contains(SingleKeyTab))
                {
                    LoginTabs.Items.Remove(SingleKeyTab);
                }
                // 离线只剩账号密码一页，隐藏分段页签条（回到与以往一致的单一登录页）。
                LoginTabs.ShowTabStrip = false;
                if (qrWasSelected)
                {
                    LoginTabs.SelectedIndex = 0;
                    ViewModel?.StopQr();
                }
            }
        }

        private void LoginTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ViewModel is null || !ReferenceEquals(e.OriginalSource, LoginTabs))
            {
                return;
            }

            if (ReferenceEquals(LoginTabs.SelectedItem, QrTab))
            {
                ViewModel.StartQrLogin();
            }
            else
            {
                ViewModel.StopQr();
            }
        }

        private async void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            // 获取用户名和密码的值
            string userName = UserNameTextBox.Text;
            string password = PasswordBox.Password;

            // 调用ViewModel中的登录方法进行验证（F12-①：真异步，不阻塞 UI 线程）
            if (ViewModel is not null)
            {
                await ViewModel.ExecuteLoginAsync(userName, password);
            }
        }

        private void CheckLoginState_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (CheckLoginState.IsEnabled)
            {
                this.Close();
            }
        }

        private void DrawerNoPasswordUsers_Closed(object sender, RoutedEventArgs e)
        {
            NopasswordListBox.SelectedItem = null;
        }
    }

    public partial class LogswitchView : LoginView
    {
        public LogswitchView(LoginViewModel loginViewModel) : base(loginViewModel)
        {
            MainShowTitle.Text = LanguageManager.Instance["LIV_SwitchLoginUserTitle"];
            LoginButton.Content = LanguageManager.Instance["LIV_SwitchLoginButtonText"];
        }
    }
}
