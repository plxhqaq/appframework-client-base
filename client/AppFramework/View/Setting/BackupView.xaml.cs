using System.Windows.Controls;
using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Setting
{
    /// <summary>
    /// BackupView.xaml 的交互逻辑（ST-13 配置与档案备份页）。
    /// 与其它 Setting 页同构：<see cref="IViewFor{T}"/> 显式接 DataContext。
    /// 每次载入刷新一次（待机快照/档案清单可能已变）。
    /// </summary>
    public partial class BackupView : IViewFor<BackupViewModel>
    {
        private BackupViewModel? _viewModel;
        public BackupViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as BackupViewModel; }

        public BackupView(BackupViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            // G8-5：把根 DataContext 作用域绑定（状态文本/集合 ItemsSource/命令/双向 SaveButtonState）迁到强类型。
            // 保留 XAML：各 x:Static LanguageManager.Instance[..] 动态源；DataGrid 列头 x:Static 与 DataGridTextColumn/模板列内 `{Binding Name}` 等行项绑定；ListBox ItemTemplate/ItemContainerStyle 内绑定。
            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.IdleStateText, view => view.IdleStateTextBlock.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.UploadStatusText, view => view.UploadStatusTextBlock.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ProfileItems, view => view.ProfileGrid.ItemsSource)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.MyBackups, view => view.MyBackupList.ItemsSource)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.PeerBackups, view => view.PeerBackupList.ItemsSource)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.UploadConfigCommand, view => view.ConfigUploadButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.UploadProfilesCommand, view => view.ProfilesUploadButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.LoadBackupsCommand, view => view.ReloadButton)
                    .DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ConfigUploadState, view => view.ConfigUploadButton.SaveButtonState)
                    .DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ProfileUploadState, view => view.ProfilesUploadButton.SaveButtonState)
                    .DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ReloadListState, view => view.ReloadButton.SaveButtonState)
                    .DisposeWith(disposables);
            });

            // 载入时先收口再刷新：防历史遗留的编辑事务（若将来恢复可编辑列）撞上 Refresh() 的 Clear()；
            // 当前版本勾选已改模板列直写 VM，事务风暴源已从根上消除，这里只是堆风保险
            Loaded += (_, _) =>
            {
                EndProfileGridEdits();
                ViewModel?.Refresh();
            };
        }

        /// <summary>结束档案表正在进行的编辑/新增事务（无事务时空操）。</summary>
        private void EndProfileGridEdits()
        {
            if (ProfileGrid is null) { return; }
            try
            {
                if (ProfileGrid.CurrentCell.IsValid)
                {
                    ProfileGrid.CommitEdit(DataGridEditingUnit.Cell, true);
                    ProfileGrid.CommitEdit(DataGridEditingUnit.Row, true);
                }
            }
            catch (System.InvalidOperationException)
            {
                // 事务态异常（如数据绑定进行中）：放弃收口，不能让其冒泡成崩溃弹窗
            }
        }
    }
}
