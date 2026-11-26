using System.Windows;
using AppFramework.ViewModels.Archive;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 范围可视化编辑窗口：表格行 + 数值轴预览编辑一个范围串（"[0,5];(1,2]" 形态）。
    /// 由 <see cref="RangeEditorLauncher"/> 模态打开，确定后由启动器读取 <see cref="ResultText"/> 回填输入框。
    /// 基类取 <c>HandyControl.Controls.Window</c>（XAML 根元素同步）：避开 GlowWindow 的光晕附属窗口。
    /// </summary>
    public partial class RangeEditorWindow : AppFramework.UI.Controls.AntWindow, IViewFor<RangeEditorViewModel>
    {
        private RangeEditorViewModel? _viewModel;

        public RangeEditorViewModel? ViewModel
        {
            get => _viewModel;
            set
            {
                _viewModel = value;
                DataContext = value;
                if (value is not null)
                {
                    value.CloseAction = () => Close();
                }
            }
        }

        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as RangeEditorViewModel; }

        /// <summary>编辑结果串（未确定时也无副作用，调用方以返回值为准）</summary>
        public string ResultText => ViewModel?.ResultText ?? string.Empty;

        public RangeEditorWindow()
        {
            InitializeComponent();

            // G8-5：把根 DataContext 作用域绑定（工具条/底栏命令、表格与预览的 ItemsSource、结果/提示文本、预览/提示可见性）迁到强类型。
            // VM 由 RangeEditorLauncher 构造后经 Edit() 赋值（非 ctor 注入），WhenActivated 在 ctor 注册、回调随窗体激活（ShowDialog 的 Loaded）执行，届时 ViewModel 已置。
            // 保留 XAML：各 x:Static LanguageManager.Instance[..] 动态源；ItemsControl.ItemTemplate/DataTemplate 内的行项绑定（RangeRowViewModel/RangeAxisTick 作用域）与 ItemContainerStyle 内的 ProportionalPanel.Ratio；算子下拉 ItemsSource 的 x:Static 选项与行内 SelectedItem/Value 双向编辑；Boolean2VisibilityConverter（模板内 IsInverted/端点可见性仍用）。
            this.WhenActivated(disposables =>
            {
                // 工具条命令
                this.BindCommand(ViewModel, vm => vm.AddRowCommand, view => view.AddRowButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CopyCommand, view => view.CopyButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.PasteCommand, view => view.PasteButton).DisposeWith(disposables);

                // 表格行集合
                this.OneWayBind(ViewModel, vm => vm.Rows, view => view.RowsItemsControl.ItemsSource).DisposeWith(disposables);

                // 数值轴预览（整体可见性 + 条形/引导线/刻度集合）
                this.OneWayBind(ViewModel, vm => vm.PreviewVisibility, view => view.PreviewPanel.Visibility).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Rows, view => view.PreviewRowsItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.AxisTicks, view => view.GuideLinesItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.AxisTicks, view => view.AxisTickLabelsItemsControl.ItemsSource).DisposeWith(disposables);

                // 结果区（只读结果串 + 丢段提示文本/可见性）
                this.OneWayBind(ViewModel, vm => vm.ResultDisplay, view => view.ResultTextBox.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.UnparsedNotice, view => view.UnparsedNoticeTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HasUnparsedNotice, view => view.UnparsedNoticeTextBlock.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);

                // 底栏命令
                this.BindCommand(ViewModel, vm => vm.OkCommand, view => view.OkButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CancelCommand, view => view.CancelButton).DisposeWith(disposables);
            });
        }

        /// <summary>
        /// 以给定范围串初始化表格并模态编辑。
        /// </summary>
        /// <returns>true = 用户点确定；false = 取消或关窗</returns>
        public bool Edit(string? rangeText)
        {
            RangeEditorViewModel viewModel = new(rangeText);
            ViewModel = viewModel;
            ShowDialog();
            return viewModel.Confirmed;
        }
    }
}
