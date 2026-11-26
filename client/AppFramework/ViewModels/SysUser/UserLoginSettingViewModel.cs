using AppFramework.Core.Share.ViewModels;
using AppFramework.Services;
using AppFramework.View.SysUser;
using ReactiveUI;

namespace AppFramework.ViewModels.SysUser
{
    public class UserLoginSettingViewModel : ViewModelBase
    {
        private readonly INavigationService _navigation;

        public UserLoginSettingViewModel(INavigationService navigation)
        {
            // G7-2：标签页 View 解析收敛到 INavigationService，本 VM 不再持有宿主全局容器
            _navigation = navigation;
            _selectedTabIndex = 0;
            EnsureContentForSelectedTab();
        }

        private int _selectedTabIndex;
        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedTabIndex, value);
                EnsureContentForSelectedTab();
            }
        }

        private System.Windows.Controls.UserControl? _userInfoContent;
        public System.Windows.Controls.UserControl? UserInfoContent
        {
            get => _userInfoContent;
            private set => this.RaiseAndSetIfChanged(ref _userInfoContent, value);
        }

        private System.Windows.Controls.UserControl? _loginSettingsContent;
        public System.Windows.Controls.UserControl? LoginSettingsContent
        {
            get => _loginSettingsContent;
            private set => this.RaiseAndSetIfChanged(ref _loginSettingsContent, value);
        }

        private System.Windows.Controls.UserControl? _userManagementContent;
        public System.Windows.Controls.UserControl? UserManagementContent
        {
            get => _userManagementContent;
            private set => this.RaiseAndSetIfChanged(ref _userManagementContent, value);
        }

        private System.Windows.Controls.UserControl? _roleManagementContent;
        public System.Windows.Controls.UserControl? RoleManagementContent
        {
            get => _roleManagementContent;
            private set => this.RaiseAndSetIfChanged(ref _roleManagementContent, value);
        }

        private void EnsureContentForSelectedTab()
        {
            switch (_selectedTabIndex)
            {
                case 0:
                    DisposeControl(UserInfoContent);
                    UserInfoContent = null;
                    UserInfoContent = GetView<LoginUserInfoView>();
                    break;
                case 1:
                    DisposeControl(LoginSettingsContent);
                    LoginSettingsContent = null;
                    LoginSettingsContent = GetView<LoginSettingView>();
                    break;
                case 2:
                    DisposeControl(UserManagementContent);
                    UserManagementContent = null;
                    UserManagementContent = GetView<UserManagementView>();
                    break;
                case 3:
                    DisposeControl(RoleManagementContent);
                    RoleManagementContent = null;
                    RoleManagementContent = GetView<RoleManagementView>();
                    break;
            }
        }

        private void DisposeControl(System.Windows.Controls.UserControl? control)
        {
            if (control is null) return;
            try
            {
                if (control is IDisposable disposableControl)
                    disposableControl.Dispose();
            }
            catch { }

            try
            {
                if (control.DataContext is IDisposable disposableContext)
                    disposableContext.Dispose();
            }
            catch { }
        }

        private T GetView<T>() where T : System.Windows.Controls.UserControl
        {
            return _navigation.ResolveView<T>()
                ?? throw new InvalidOperationException($"View {typeof(T).Name} 未在 DI 容器注册");
        }
    }
}
