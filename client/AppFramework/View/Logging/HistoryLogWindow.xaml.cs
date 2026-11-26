using System.Windows;
using AppFramework.ViewModels.Logging;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Logging
{
    /// <summary>
    /// 历史日志查询窗口：按时间/级别/分类/关键词筛选客户端落盘日志，并把命中结果整合成一张可筛选、可导出、可看堆栈的表。
    /// 由 <see cref="HistoryLogLauncher"/> 非模态打开，单实例复用。
    /// <para>
    /// 绑定一律走代码侧（同 <c>RangeEditorWindow</c> 范式）：XAML 里只保留 x:Static 本地化资源与 DataTemplate 行项绑定，
    /// 视图根节点不依赖 DataContext，便于静态检查（check-xaml-bindings）。
    /// </para>
    /// </summary>
    public partial class HistoryLogWindow : AppFramework.UI.Controls.AntWindow, IViewFor<HistoryLogViewModel>
    {
        private bool _initialQueryStarted;

        private HistoryLogViewModel? _viewModel;

        public HistoryLogViewModel? ViewModel
        {
            get => _viewModel;
            set
            {
                _viewModel = value;
                DataContext = value;
            }
        }

        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as HistoryLogViewModel; }

        public HistoryLogWindow(HistoryLogViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            this.WhenActivated(disposables =>
            {
                // 筛选条件
                this.OneWayBind(ViewModel, vm => vm.RangePresets, view => view.RangePresetComboBox.ItemsSource).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SelectedPreset, view => view.RangePresetComboBox.SelectedItem).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.StartTime, view => view.StartTimePicker.SelectedDateTime).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.EndTime, view => view.EndTimePicker.SelectedDateTime).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.Keyword, view => view.KeywordTextBox.Text).DisposeWith(disposables);

                // 级别胶囊 / 分类胶囊（IsChecked 为 bool?，ReactiveUI 自带 bool ↔ bool? 的转换）
                this.Bind(ViewModel, vm => vm.ShowVerbose, view => view.VerboseChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowDebug, view => view.DebugChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowInformation, view => view.InformationChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowWarning, view => view.WarningChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowError, view => view.ErrorChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowFatal, view => view.FatalChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowSystem, view => view.SystemChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowUserAction, view => view.UserActionChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowConfig, view => view.ConfigChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowExternal, view => view.ExternalChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowDevice, view => view.DeviceChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowTest, view => view.TestChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowData, view => view.DataChip.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ShowSecurity, view => view.SecurityChip.IsChecked).DisposeWith(disposables);

                // 命令
                this.BindCommand(ViewModel, vm => vm.QueryCommand, view => view.QueryButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ResetCommand, view => view.ResetButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ExportCommand, view => view.ExportButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenLogDirectoryCommand, view => view.OpenDirectoryButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CopySelectedCommand, view => view.CopySelectedButton).DisposeWith(disposables);

                // 结果表
                this.OneWayBind(ViewModel, vm => vm.Entries, view => view.ResultDataGrid.ItemsSource).DisposeWith(disposables);
                // 行选中双向：DataGrid.SelectedItem 为 object，显式转换函数保住「无选中 = null」语义
                this.Bind(ViewModel, vm => vm.SelectedEntry, view => view.ResultDataGrid.SelectedItem,
                    row => (object)row!, item => item as LogEntryRow).DisposeWith(disposables);

                // 汇总与空态
                this.OneWayBind(ViewModel, vm => vm.SummaryText, view => view.SummaryTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.TruncatedTip, view => view.TruncatedTipTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HasTruncatedTip, view => view.TruncatedTipTextBlock.Visibility, ToVisibility).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsEmpty, view => view.EmptyTipTextBlock.Visibility, ToVisibility).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsBusy, view => view.BusyTipTextBlock.Visibility, ToVisibility).DisposeWith(disposables);

                // 详情区
                this.OneWayBind(ViewModel, vm => vm.HasSelection, view => view.DetailPanel.Visibility, ToVisibility).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HasSelection, view => view.DetailEmptyTextBlock.Visibility,
                    hasSelection => hasSelection ? Visibility.Collapsed : Visibility.Visible).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SelectedEntry, view => view.DetailMessageTextBox.Text,
                    row => row?.Message ?? string.Empty).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SelectedEntry, view => view.DetailExceptionTextBox.Text,
                    row => row?.ExceptionText ?? string.Empty).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SelectedEntry, view => view.DetailExceptionTextBox.Visibility,
                    row => row is { HasException: true } ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);

                // 首屏：默认查一次「今天」，避免打开就是一张空表
                if (!_initialQueryStarted)
                {
                    _initialQueryStarted = true;
                    ViewModel?.LoadInitial();
                }
            });
        }

        private static Visibility ToVisibility(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    }
}
