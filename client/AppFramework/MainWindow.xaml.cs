using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Themes;
using AppFramework.UI.Controls;
using AppFramework.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;
// 本工程 UseWindowsForms=true + ImplicitUsings，System.Windows.Forms 是隐式全局 using，
// KeyEventArgs / ModifierKeys 在两个命名空间里同名，靠别名固定到 WPF 那一套（不写全限定名是为了方法体不糊满命名空间）
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ModifierKeys = System.Windows.Input.ModifierKeys;

namespace AppFramework
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : HandyControl.Controls.Window, IViewFor<MainViewModel>
    {
        private IConfigManager _configManager;
        private MainViewModel? _mainViewModel;
        private bool _isCheckClosing = true;

        public MainViewModel? ViewModel { get => _mainViewModel; set => _mainViewModel = value; }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as MainViewModel; }

        public MainWindow(MainViewModel mainViewModel, IConfigManager configManager)
        {
            InitializeComponent();
            // 窗口标题/任务栏名称 = 安装的产品中文名（如 绝缘耐压测试），不暴露 AppFramework 框架名。
            // 产品名来自安装事实（AppProductName 已注入 AppInfoStore），不随界面语言切换变化。
            Title = AppInfoStore.Current.ProductName;
            ViewModel = mainViewModel;
            _configManager = configManager;
            SoftwareSettings softwareSettings = _configManager.Get<SoftwareSettings>();
            // 设置NonClientAreaContent的选中语言
            NonClientAreaContent.SelectedLanguage = softwareSettings.Culture ?? new CultureInfo("zh-CN");
            ThemeManager.Instance.ChangeTheme(softwareSettings.Theme);

            // ===== 搜索模式接线（控件存活期 == 窗口存活期，故这几个订阅放构造器、不进 WhenActivated）=====
            // 侧栏过滤时上抛的命中页序列：VM 只握这一份，跨页导航据此查表（普通属性回写，不走绑定：
            // 集合每次都是新实例，双向绑定容易在实例替换上丢订阅）
            SideMenuControl.MatchedPageKeysChanged += keys =>
            {
                if (ViewModel is { } menuViewModel)
                {
                    menuViewModel.SearchMatchedPageKeys = keys;
                }
            };
            // 切换区走到本页边界时问一句：还有别的命中页就跳过去（新页会经“导航→定位”管道重新进搜索模式），
            // 没有就交给标记层在本页内回绕
            MatchMarkLayer.StepPageRequested += delta => ViewModel?.TryNavigateToRelativeMatchedPage(delta) == true;
            // F3 / Shift+F3 / Esc 只在搜索模式下接管，其余按键一律放行
            PreviewKeyDown += OnSearchPreviewKeyDown;
            // ST-12 版本与更新入口已迁至“云服务”侧栏分组（见 MainViewModel.BuildMenuGroups），不再从状态栏卡片进入

            // 使用WhenActivated来设置ReactiveUI绑定
            this.WhenActivated(disposables =>
            {
                // 绑定NonClientAreaContent的ChangeLanguageCommand到ViewModel的ChangeLanguageCommand
                this.OneWayBind(ViewModel, vm => vm.ChangeLanguageCommand, view => view.NonClientAreaContent.ChangeLanguageCommand)
                    .DisposeWith(disposables);
                // 绑定CurrentView到ContentControl
                this.OneWayBind(ViewModel, vm => vm.CurrentView, view => view.ContentControl.Content)
                    .DisposeWith(disposables);

                // 日志面板相关绑定（权限检查已融入 Command 的 CanExecute，BindCommand 自动映射到 IsEnabled）
                this.OneWayBind(ViewModel, vm => vm.Logs, view => view.LogsListBox.ItemsSource)
                    .DisposeWith(disposables);

                // 命令绑定
                this.BindCommand(ViewModel, vm => vm.ClearLogsCommand, view => view.ClearLogsButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenLogDirectoryCommand, view => view.OpenLogDirectoryButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenHistoryLogCommand, view => view.HistoryLogButton)
                    .DisposeWith(disposables);

                // 侧栏控件绑定（本窗口无 DataContext，统一走代码侧绑定）
                this.OneWayBind(ViewModel, vm => vm.MenuGroups, view => view.SideMenuControl.ItemsSource)
                    .DisposeWith(disposables);
                // 菜单搜索关键词（双向）：过滤在 SideBarControl 内完成，VM 只留一份文本供跳转后页内定位使用
                this.Bind(ViewModel, vm => vm.MenuSearchText, view => view.SideMenuControl.SearchText)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SelectCmd, view => view.SideMenuControl.SelectCommand)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsLoggedIn, view => view.SideMenuControl.IsLoggedIn)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CurrentUserName, view => view.SideMenuControl.CurrentUserName)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CurrentUserRole, view => view.SideMenuControl.CurrentUserRole)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CustomAvatarPath, view => view.SideMenuControl.Avatar)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LoginCommand, view => view.SideMenuControl.LoginCommand)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ShowUserLoginSettingCommand, view => view.SideMenuControl.UserLoginSettingCommand)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LogswitchCommand, view => view.SideMenuControl.SwitchUserCommand)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LogoutCommand, view => view.SideMenuControl.LogoutCommand)
                    .DisposeWith(disposables);
                // 页面文案索引的后台构建状态：加载圈（搜索框右端转圈）与“建完补跑一次搜索”的版本号。
                // 仍走代码侧绑定：本窗口无 DataContext，XAML 经典绑定不生效
                this.OneWayBind(ViewModel, vm => vm.IsMenuSearchIndexLoading, view => view.SideMenuControl.IsSearchIndexLoading)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.MenuSearchFilterRevision, view => view.SideMenuControl.FilterRevision)
                    .DisposeWith(disposables);
                // 清空搜索框 = 退出搜索模式（点切换区的关闭叉走的是层自己的 EndSearch，这条是另一个入口）。
                // WhenAnyValue 订阅时会先回放一次当前值，空关键词下 EndSearch 本就是空操作，不必额外设防
                this.WhenAnyValue(x => x.ViewModel!.MenuSearchText)
                    .Subscribe(text =>
                    {
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            MatchMarkLayer.EndSearch();
                        }
                    })
                    .DisposeWith(disposables);
                // 底部状态栏三段式控件的数据注入（本窗口无 DataContext，XAML 经典绑定不生效，统一走代码侧绑定）
                // 中：设备连接状态指示灯集合（元素自带 StateColor / ToolTip）
                this.OneWayBind(ViewModel, vm => vm.HardwareStatus.Indicators, view => view.ShellStatusBar.Indicators)
                    .DisposeWith(disposables);
                // 左：软件运行时长与当前日期时间（每秒刷新）
                this.OneWayBind(ViewModel, vm => vm.AppRuntimeText, view => view.ShellStatusBar.RuntimeText)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CurrentDateTimeText, view => view.ShellStatusBar.DateTimeText)
                    .DisposeWith(disposables);
                // 运行时长右侧：当前账户自动退出倒计时（文本 + 是否可见，来自 MainViewModel 每秒读 SysSharedResources 的计时器）
                this.OneWayBind(ViewModel, vm => vm.LogoutCountdownText, view => view.ShellStatusBar.LogoutCountdownText)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LogoutCountdownVisible, view => view.ShellStatusBar.LogoutCountdownVisible)
                    .DisposeWith(disposables);
                // 最左：服务器连接指示灯（颜色 + 悬停提示，数据来自 MainViewModel 订阅网关状态流）
                this.OneWayBind(ViewModel, vm => vm.ServerStateBrush, view => view.ShellStatusBar.ServerStateBrush)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ServerStateToolTip, view => view.ShellStatusBar.ServerStateToolTip)
                    .DisposeWith(disposables);

                // 搜索命中项跳转后的页内文本定位：VM 不认识视觉树，遍历与标记只能在看得到内容宿主的一侧做
                if (ViewModel is { } mainViewModel)
                {
                    mainViewModel.LocateTextRequested.RegisterHandler(context =>
                    {
                        string keyword = context.Input;
                        // 新页刚赋给 ContentControl 时元素还没进视觉树，直接遍历一定空手；
                        // Loaded 优先级排在一轮布局/渲染之后（WPF 的 DispatcherPriority 没有 ContentRendered 成员，它只是 Window 的事件），
                        // 同时也赶在内容控件淡入过渡完成之后，不与过渡抢时序。
                        // 收集、滚动、标记、切换区全部交给层：本处只负责“在正确的时机把内容宿主交出去”
                        Dispatcher.BeginInvoke(
                            () => MatchMarkLayer.BeginSearch(ContentControl, keyword),
                            DispatcherPriority.Loaded);
                    }).DisposeWith(disposables);
                }
            });
        }

        public void Shutdown()
        {
            _isCheckClosing = false;
            this.Close();
        }

        /// <summary>
        /// 搜索模式下的快捷键：F3 下一条、Shift+F3 上一条、Esc 退出（与主流编辑器的查找框一致）。
        /// 只在层处于搜索模式时接管，否则一律放行：页面上的输入框、列表键盘导航不该被窗口抢按键。
        /// 用 PreviewKeyDown 而不是 KeyDown：内容页的控件常常自己就把按键处理掉了，冒泡到不了窗口。
        /// Esc 退出后若要重新进入搜索模式，再点一次侧栏结果即可（重新导航就会重新收集命中）。
        /// </summary>
        private void OnSearchPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!MatchMarkLayer.IsSearchActive)
            {
                return;
            }

            // Alt 组合下 WPF 把按键报成 System，得回到 SystemKey 才认得出 F3 / Esc
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.F3)
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    MatchMarkLayer.StepPrevious();
                }
                else
                {
                    MatchMarkLayer.StepNext();
                }

                e.Handled = true;
            }
            else if (key == Key.Escape)
            {
                MatchMarkLayer.EndSearch();
                e.Handled = true;
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            var settings = _configManager.Get<SoftwareSettings>();
            switch (settings.CloseEvent)
            {
                case AppCloseEventType.ShowCloseConfirmation:
                    if (_isCheckClosing)
                    {
                        var result = AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["MW_ConfirmExitText"], LanguageManager.Instance["MW_SoftwareCloseConfirmText"], MessageBoxButton.OKCancel, MessageBoxImage.Question);
                        if (result != MessageBoxResult.OK)
                        {
                            e.Cancel = true;
                        }
                    }
                    _isCheckClosing = true;
                    break;
                case AppCloseEventType.MinimizeToSystemTray:
                    if (_isCheckClosing)
                    {
                        e.Cancel = true;
                        this.Hide();
                        MW_NotifyIcon.ShowBalloonTip(AppInfoStore.Current.ProductName, LanguageManager.Instance["MW_Tray_MinimizedToTrayTip"], HandyControl.Data.NotifyIconInfoType.Info);
                    }
                    _isCheckClosing = true;
                    break;
                case AppCloseEventType.CloseDirectly:
                    break;
                default:
                    break;
            }

            // 真正退出（未被确认框“取消”/托盘最小化取消）时，连带关闭独立顶层的历史日志窗、文档阅读窗与设备功能窗，
            // 否则 ShutdownMode=OnLastWindowClose 下它们会成为“最后窗口”而阻止进程退出（托盘已隐藏主窗）。
            if (e.Cancel)
            {
                return;
            }

            AppFramework.ViewModels.Logging.HistoryLogLauncher.CloseIfOpen();
            AppFramework.ViewModels.Setting.DocumentReaderLauncher.CloseIfOpen();

            foreach (AppFramework.View.Home.DeviceFunctionWindow window
                     in System.Windows.Application.Current.Windows.OfType<AppFramework.View.Home.DeviceFunctionWindow>().ToArray())
            {
                window.Close();
            }
        }

        private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            // No-op: handler exists to satisfy XAML event binding.
            // Future: handle visibility transitions if needed.
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            if (MW_NotifyIcon != null)
            {
                MW_NotifyIcon.Dispose();
            }
        }
    }
}