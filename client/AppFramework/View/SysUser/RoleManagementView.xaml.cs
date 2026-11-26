using System.Windows;
using System.Windows.Controls;
using AppFramework.Resources.StyleManager;
using AppFramework.ViewModels.SysUser;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.SysUser
{
    /// <summary>
    /// RoleManagementView.xaml 的交互逻辑
    /// </summary>
    public partial class RoleManagementView : System.Windows.Controls.UserControl, IViewFor<RoleManagementViewModel>
    {
        private RoleManagementViewModel? _viewModel;
        public RoleManagementViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as RoleManagementViewModel; }

        public RoleManagementView(RoleManagementViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            // G8-5：把根 DataContext 作用域中可安全强类型化的部分（工具条/弹窗命令、角色列表与选中、弹窗开合、
            // 标题/错误文本、只读与按钮可见性）迁到 WhenActivated。
            // 有意保留在 XAML（高风险/非根作用域）：嵌套 DTO 双向编辑 `EditRole.RoleName`/`RoleDescription`（子对象路径 TwoWay）与只读回显、
            // `EditRole.CreateTime`/`UpdateTime` 的 StringFormat、`Transfer` 自定义控件（SelectedItems 双向 DP + IsMoveEnable 转换器）、
            // DataGrid 列绑定与操作列模板内 RelativeSource AncestorType 回找 VM 的行命令、Style 内 DataTrigger、各 x:Static 语言/字号源。
            this.WhenActivated(disposables =>
            {
                this.BindCommand(ViewModel, vm => vm.RefreshCommand, view => view.RefreshButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddRoleCommand, view => view.AddRoleButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAddRole, view => view.AddRoleButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Roles, view => view.RoleDataGrid.ItemsSource).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SelectedRoleItem, view => view.RoleDataGrid.SelectedItem).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsEditDialogOpen, view => view.EditDialogHost.IsOpen).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.DialogTitle, view => view.DialogTitleText.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsRoleEditReadOnly, view => view.RoleNameReadOnlyTextBlock.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.RoleNameErrorMessage, view => view.RoleNameErrorTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HasRoleNameError, view => view.RoleNameErrorTextBlock.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CloseEditDialogCommand, view => view.CloseDialogButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveRoleCommand, view => view.SaveRoleButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsAddNew, view => view.SaveRoleButton.Visibility, value => value ? Visibility.Collapsed : Visibility.Visible).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveAndNewCommand, view => view.SaveAndNewButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsAddNew, view => view.SaveAndNewButton.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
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
        }

        /// <summary>本表全列为 Auto 宽度：字号变化后翻转一次宽度类型以触发重新测量</summary>
        private void RefreshColumnWidths()
        {
            foreach (var column in RoleDataGrid.Columns)
            {
                column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
                column.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
            }
        }

        // DataGrid 行号显示，WPF 无声明式替代，保留 code-behind
        private void DataGrid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            e.Row.Header = e.Row.GetIndex() + 1;
        }
    }
}
