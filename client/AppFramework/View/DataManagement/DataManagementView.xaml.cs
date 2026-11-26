using System.Windows;
using AppFramework.ViewModels.DataManagement;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.DataManagement
{
    /// <summary>
    /// DataManagementView.xaml 的交互逻辑
    /// </summary>
    public partial class DataManagementView : IViewFor<DataManagementViewModel>
    {
        private DataManagementViewModel? _viewModel;
        public DataManagementViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as DataManagementViewModel; }

        public DataManagementView(DataManagementViewModel dataManagementViewModel)
        {
            InitializeComponent();
            ViewModel = dataManagementViewModel;

            // G8-5：把根 DataContext 作用域绑定（三个清理区块的勾选/天数/结果筛选双向、容量卡与预览文本、
            // 底部功能栏命令与刷新按钮态、压缩遮罩显隐，以及配置/档案两区的路径文本、目录命令与两份文件列表）迁到强类型。
            // 保留 XAML：各 x:Static LanguageManager.Instance[..] / FontSizeManager.Instance 动态源；
            // ListBox ItemTemplate 内 ConfigFileItem（FileName/SizeText/ModifiedText）行项绑定（模板作用域）。
            this.WhenActivated(disposables =>
            {
                // 区块一：历史数据
                this.Bind(ViewModel, vm => vm.CleanHistorySelected, view => view.CleanHistoryCheckBox.IsChecked).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TotalRecordsText, view => view.TotalRecordsValueText.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TotalDatasText, view => view.TotalDatasValueText.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.DatabaseSizeText, view => view.DatabaseSizeValueText.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.RetentionDays, view => view.RetentionDaysUpDown.Value).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ResultFilterIndex, view => view.ResultFilterComboBox.SelectedIndex).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.PreviewHistoryText, view => view.PreviewHistoryTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsSqlite, view => view.CompressPanel.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CompactDatabaseCommand, view => view.CompactDatabaseButton).DisposeWith(disposables);

                // 区块二：测试数据文件
                this.Bind(ViewModel, vm => vm.CleanTestFilesSelected, view => view.CleanTestFilesCheckBox.IsChecked).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TestDataPath, view => view.TestDataPathText.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenTestDataDirectoryCommand, view => view.OpenTestDataDirButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TestDataUsageText, view => view.TestDataUsageTextBlock.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.TestFileDays, view => view.TestFileDaysUpDown.Value).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TestFilePreviewText, view => view.TestFilePreviewTextBlock.Text).DisposeWith(disposables);

                // 区块三：日志文件
                this.Bind(ViewModel, vm => vm.CleanLogsSelected, view => view.CleanLogsCheckBox.IsChecked).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LogPath, view => view.LogPathText.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenLogDirectoryCommand, view => view.OpenLogDirButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LogUsageText, view => view.LogUsageTextBlock.Text).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.LogDays, view => view.LogDaysUpDown.Value).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LogPreviewText, view => view.LogPreviewTextBlock.Text).DisposeWith(disposables);

                // Tab1 底部功能栏：按钮组（压缩中隐藏）+ 压缩进行中遮罩（互斥显隐）
                this.OneWayBind(ViewModel, vm => vm.IsCompacting, view => view.ActionButtonsPanel.Visibility, value => value ? Visibility.Collapsed : Visibility.Visible).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.PreviewSelectedCommand, view => view.PreviewButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ExportAndCleanSelectedCommand, view => view.ExportCleanButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CleanSelectedCommand, view => view.CleanButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.RefreshCommand, view => view.RefreshButtonTab1).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.RefreshButtonState, view => view.RefreshButtonTab1.SaveButtonState).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsCompacting, view => view.CompactingIndicatorPanel.Visibility, value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);

                // Tab2 配置信息：目录路径 + 打开命令 + 文件列表；档案同构；底部导出/刷新功能栏
                this.OneWayBind(ViewModel, vm => vm.ConfigPath, view => view.ConfigPathText.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenConfigDirectoryCommand, view => view.OpenConfigDirButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ConfigFiles, view => view.ConfigFilesListBox.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ProfilePath, view => view.ProfilePathText.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenProfileDirectoryCommand, view => view.OpenProfileDirButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ProfileFiles, view => view.ProfileFilesListBox.ItemsSource).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ExportConfigCommand, view => view.ExportConfigButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ExportProfileCommand, view => view.ExportProfileButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.RefreshCommand, view => view.RefreshButtonTab2).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.RefreshButtonState, view => view.RefreshButtonTab2.SaveButtonState).DisposeWith(disposables);

                // Tab3 临时数据：分类列表（行内 CheckBox 双向绑 IsSelected）+ 合计文本 + 刷新/清理命令
                this.OneWayBind(ViewModel, vm => vm.TempCategories, view => view.TempListBox.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TempTotalSizeText, view => view.TempTotalSizeTextBlock.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CleanTempCommand, view => view.CleanTempButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.RefreshTempCommand, view => view.RefreshButtonTab3).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.TempRefreshButtonState, view => view.RefreshButtonTab3.SaveButtonState).DisposeWith(disposables);
            });
        }
    }
}
