using AppFramework.ViewModels.SysUser;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.SysUser
{
    /// <summary>
    /// UserLoginSettingView.xaml 的交互逻辑
    /// </summary>
    public partial class UserLoginSettingView : IViewFor<UserLoginSettingViewModel>
    {
        private UserLoginSettingViewModel? _viewModel;
        public UserLoginSettingViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as UserLoginSettingViewModel; }

        public UserLoginSettingView(UserLoginSettingViewModel userLoginSettingViewModel)
        {
            InitializeComponent();
            ViewModel = userLoginSettingViewModel;

            // G8-5：把根 DataContext 作用域绑定迁到强类型（本页含双向 this.Bind 样例）。
            // 保留 XAML：各 TabItem.Header 的 x:Static LanguageManager.Instance[...] 动态源。
            this.WhenActivated(disposables =>
            {
                // 双向：TabControl.SelectedIndex ↔ VM.SelectedTabIndex（切页时 VM 惰性构建对应内容 View）
                this.Bind(ViewModel, vm => vm.SelectedTabIndex, view => view.MainTabControl.SelectedIndex)
                    .DisposeWith(disposables);
                // 单向：四个 TabItem.Content ← VM 滞后创建的内容控件
                this.OneWayBind(ViewModel, vm => vm.UserInfoContent, view => view.TabUserInfo.Content)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LoginSettingsContent, view => view.TabLoginSettings.Content)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.UserManagementContent, view => view.TabUserManagement.Content)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.RoleManagementContent, view => view.TabRoleManagement.Content)
                    .DisposeWith(disposables);
            });
        }
    }
}
