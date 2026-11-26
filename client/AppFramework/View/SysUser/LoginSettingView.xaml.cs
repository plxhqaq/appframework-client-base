using AppFramework.ViewModels.SysUser;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.SysUser
{
    /// <summary>
    /// LoginSettingView.xaml 的交互逻辑
    /// </summary>
    public partial class LoginSettingView : IViewFor<LoginSettingViewModel>
    {
        private LoginSettingViewModel? _viewModel;
        public LoginSettingViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as LoginSettingViewModel; }

        public LoginSettingView(LoginSettingViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            // G8-5：把根 DataContext 作用域里可安全迁移的子集（三命令 / IsEnabled / 两 ComboBox ItemsSource / SaveButtonState 自定义 DP 双向）
            // 改为强类型绑定。保留 XAML：嵌套 LoginSetting.* 双向（DefaultUser/AutoLoginDefaultUser/IsAutoQuit/AutoQuitSeconds/QuitUser/
            // RememberUserDays/RememberUser.UserName/IsAllowEmptyUserName/IsAllowEmptyPassword）—— DTO 子对象双向属高风险面；
            // 依赖 Boolean2VisibilityConverter 的可见性绑定与 LanguageManager/FontSizeManager x:Static 动态源同例保留。
            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.Users, view => view.DefaultUserCombo.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Users, view => view.QuitUserCombo.ItemsSource).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ResetToDefaultCommand, view => view.ResetToDefaultButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.LoadSettingsCommand, view => view.LoadSettingsButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveSettingsCommand, view => view.SaveButton).DisposeWith(disposables);
                // 登录设置修改门控：无 EditLoginSetting（如工程师临时/扫码身份）时，整页输入与“恢复默认/保存”禁用，只读浏览；
                // “重新加载”不属修改，保持可用。
                this.OneWayBind(ViewModel, vm => vm.CanEdit, view => view.SettingsHost.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanEdit, view => view.ResetToDefaultButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanSave, view => view.SaveButton.IsEnabled).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SaveState, view => view.SaveButton.SaveButtonState).DisposeWith(disposables);
            });
        }
    }
}
