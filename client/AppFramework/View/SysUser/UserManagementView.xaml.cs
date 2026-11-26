using System.Windows;
using System.Windows.Controls;
using AppFramework.Resources.StyleManager;
using AppFramework.ViewModels.SysUser;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.SysUser
{
    /// <summary>
    /// UserManagementView.xaml 的交互逻辑
    /// </summary>
    public partial class UserManagementView : System.Windows.Controls.UserControl, IViewFor<UserManagementViewModel>
    {
        private UserManagementViewModel? _viewModel;
        public UserManagementViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as UserManagementViewModel; }

        public UserManagementView(UserManagementViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            // G8-5：只迁根 DataContext 作用域的“外层壳”到 WhenActivated（本页为“只迁安全子集、风险项就地保留”的部分迁移页）。
            // 有意保留在 XAML（高风险）：编辑/重置弹窗内层表单的 `EditUser.*` 嵌套双向（UserName/SysRole/IsEnable/Telephone/Email/Description/Remark）、
            // PasswordBox→UnsafePassword 的 ElementName 跨控件镜像、`Visibility={Binding IsChecked, ElementName=ShowMore}`、Style 内逐字段 DataTrigger、
            // ComboBox Roles+SelectedItem(EditUser.SysRole) 混合、CheckBox.IsChecked(EditUser.IsEnable) 嵌套、逐字段错误文本/可见性、各 x:Static 标签。
            this.WhenActivated(disposables =>
            {
                // 工具栏：刷新 + 添加用户（命令 + 权限可用性；Click 处理器保留）
                this.BindCommand(ViewModel, vm => vm.RefreshCommand, view => view.RefreshButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddUserCommand, view => view.AddUserButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAddUser, view => view.AddUserButton.IsEnabled).DisposeWith(disposables);

                // 用户列表：ItemsSource + 选中行双向（DataGrid.SelectedItem 为 object，显式转换函数保与 WPF 等价的引用回推）
                this.OneWayBind(ViewModel, vm => vm.Users, view => view.UserDataGrid.ItemsSource).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SelectedUserItem, view => view.UserDataGrid.SelectedItem,
                    v => v, v => v as UserItemViewModel).DisposeWith(disposables);

                // 编辑弹窗外壳：开合 + 标题 + “更多”展开开关 + 关闭/保存命令 + 保存/新增按钮互斥可见
                this.OneWayBind(ViewModel, vm => vm.IsEditDialogOpen, view => view.EditDialogHost.IsOpen).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.DialogTitle, view => view.EditDialogTitle.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IsShowMore, view => view.ShowMore.IsChecked).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CloseEditDialogCommand, view => view.CloseEditDialogButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveUserCommand, view => view.SaveButton).DisposeWith(disposables);
                // SaveButton 原用 Boolean2VisibilityReConverter（编辑态可见）、AddNewButton 原用 Boolean2VisibilityConverter（新增态可见）→ lambda 等价
                this.OneWayBind(ViewModel, vm => vm.IsAddNew, view => view.SaveButton.Visibility, v => v ? Visibility.Collapsed : Visibility.Visible).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsAddNew, view => view.AddNewButton.Visibility, v => v ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);

                // 重置密码弹窗外壳：开合 + 关闭命令
                this.OneWayBind(ViewModel, vm => vm.IsResetPasswordDialogOpen, view => view.ResetPasswordDialogHost.IsOpen).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CloseResetPasswordDialogCommand, view => view.CloseResetPasswordDialogButton).DisposeWith(disposables);
            });

            // 行高/列头高已由 AntTable 的 AntDataGridBaseStyle 绑 FontSizeManager 自动跟随字号，
            // 此处不得再赋本地值（本地值会压住样式里的绑定）；
            // 留下的仅剩列宽重测：Width=Auto 的列在字号变化后不会自行重新测量，需 Star→Auto 翻转强制重算
            RefreshColumnWidths();
            FontSizeManager.Instance.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(FontSizeManager.BodyFontSize))
                {
                    RefreshColumnWidths();
                }
            };

            // View/VM 为常驻单例：每次切回本页时重载，同步角色管理页对角色的增删（刷新角色下拉与用户列表）
            IsVisibleChanged += UserManagementView_IsVisibleChanged;
        }

        private async void UserManagementView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true && ViewModel is { } vm)
            {
                await vm.ReloadOnShowAsync();
            }
        }

        /// <summary>本表全列为 Auto 宽度：字号变化后翻转一次宽度类型以触发重新测量</summary>
        private void RefreshColumnWidths()
        {
            foreach (var column in UserDataGrid.Columns)
            {
                column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
                column.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
            }
        }

        // 以下事件保留 code-behind：PasswordBox 密码无法 TwoWay 绑定；Click 读取密码框值/清 UI 验证状态，VM 不应感知 View 控件
        private void TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasUserNameError = false;
                vm.UserNameErrorMessage = string.Empty;
            }
        }

        private void AddNewButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.SaveUser(this.Password.Password, this.PasswordConfirm.Password);
            }
        }

        private void PasswordTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasPasswordError = false;
                vm.PasswordErrorMessage = string.Empty;
            }
        }

        private void PasswordConfirmTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasPasswordComfirmError = false;
                vm.PasswordComfirmErrorMessage = string.Empty;
            }
        }

        private void DataGrid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            e.Row.Header = e.Row.GetIndex() + 1;
        }

        /// <summary>
        /// 重置密码提交。阶段 4 D4b：VM 侧 <c>ResetPasswordAsync</c> 已收为 <see cref="Task"/>，
        /// <c>async void</c> 只留在本处——WPF 事件签名必须是 void，且未处理异常有 App_DispatcherUnhandledException 兜底。
        /// </summary>
        private async void ResetPasswordButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                await vm.ResetPasswordAsync(this.NowPassword.Password, this.ResetPassword.Password, this.ResetPasswordConfirm.Password);
            }
        }

        private void NowPasswordTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasResetPasswordOldError = false;
                vm.ResetPasswordErrorMessage = string.Empty;
            }
        }

        private void ResetPasswordTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasResetPasswordError = false;
                vm.ResetPasswordErrorMessage = string.Empty;
            }
        }

        private void ResetPasswordConfirmTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasResetPasswordComfirmError = false;
                vm.ResetPasswordErrorMessage = string.Empty;
            }
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasResetPasswordError = false;
                vm.HasResetPasswordOldError = false;
                vm.HasResetPasswordComfirmError = false;
                vm.ResetPasswordErrorMessage = string.Empty;
            }
            ResetPassword.Password = string.Empty;
            ResetPasswordConfirm.Password = string.Empty;
            NowPassword.Password = string.Empty;
        }

        private void AddNewPrevButton_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is UserManagementViewModel vm)
            {
                vm.HasPasswordError = false;
                vm.HasPasswordComfirmError = false;
                vm.PasswordErrorMessage = string.Empty;
                vm.PasswordComfirmErrorMessage = string.Empty;
            }
            Password.Password = string.Empty;
            PasswordConfirm.Password = string.Empty;
        }
    }
}
