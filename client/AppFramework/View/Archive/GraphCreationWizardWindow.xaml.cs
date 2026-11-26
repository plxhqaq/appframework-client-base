using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Legacy;
using AppFramework.UI.Controls;
using AppFramework.ViewModels.Archive;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 数据链创建向导窗口（表格模式）。
    ///
    /// 交互口径：
    /// ① 开窗后不碰当前图：用户可以直接在表格里手工新增行，也可以导入老程序档案自动填表（导入是可选步骤）
    ///    → 校对测试项/计算项 → 点「生成数据链」；
    /// ② 表格里的范围列可以直接双击（或点单元格内的小按钮）打开可视化范围编辑器，确定后写回；
    /// ③ 生成前由 VM 跑转换体检 + <c>GraphValidator.ValidateDetailed</c> 自检，任何 Error 都只进诊断区；
    /// ④ 通过后弹自研确认框（<see cref="AntMessageBox"/>），确认才「整图替换」（旧图入撤销栈，画布上一步撤销即可回退）；
    /// ⑤ 归档/文件对话框属视图职责，VM 只持有回调（<see cref="GraphCreationWizardViewModel.PickArchiveFile"/>、
    ///    <see cref="GraphCreationWizardViewModel.ConfirmReplace"/> 与 <see cref="GraphCreationWizardViewModel.ConfirmDiscard"/>），
    ///    不在 ViewModel 里引用 Microsoft.Win32 或 AntMessageBox。
    /// </summary>
    public partial class GraphCreationWizardWindow : AntWindow
    {
        private GraphCreationWizardViewModel? _viewModel;

        public GraphCreationWizardWindow()
        {
            InitializeComponent();
        }

        /// <summary>以模态方式为指定编辑器打开向导。</summary>
        public void ShowFor(GraphEditorViewModel owner)
        {
            _viewModel = new GraphCreationWizardViewModel(owner)
            {
                CloseAction = Close,
                PickArchiveFile = PickArchiveFile,
                ConfirmReplace = ConfirmReplace,
                // 换档案 / 重导前丢弃表格改动的确认：与整图替换同一个 Yes/No 对话框，只是文案由 VM 传
                ConfirmDiscard = ConfirmReplace
            };

            DataContext = _viewModel;
            ShowDialog();
        }

        /// <summary>选择老程序导出档案（一个 JSON 文件，可能内含多个档案对象）。</summary>
        private string? PickArchiveFile()
        {
            // 本工程全局导入里同时有 WinForms 的 OpenFileDialog/MessageBox，必须写全名消歧
            Microsoft.Win32.OpenFileDialog dialog = new()
            {
                Title = LanguageManager.Instance["GCW_ImportArchive"],
                Filter = "JSON (*.json)|*.json|*.*|*.*",
                CheckFileExists = true,
                Multiselect = false
            };

            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        /// <summary>Yes/No 确认（整图替换与「换档案丢弃表格改动」共用；标题恒为本向导标题）。</summary>
        private bool ConfirmReplace(string message)
            => AntMessageBox.Show(
                message,
                LanguageManager.Instance["GCW_Title"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) == MessageBoxResult.Yes;

        /// <summary>
        /// 两张向导表的行号列：行头显示从 1 开始的序号。
        /// 配合 <c>SelectionUnit="CellOrRowHeader"</c>，点行号即选中整行（删除行的目标是 SelectedRow）；
        /// 行头宽度固定为 52（见 XAML），行头内容靠 LoadingRow 填，不用 hc 的 ShowRowNumber（会改全局行头样式）。
        /// 同时逐行订阅属性变更：向导表列合计宽恒大于可视宽（出横向滚动条），WPF 在这种状态下不会因
        /// 单元格内容变长重算 Auto 列宽，需要视图侧补一次重算（见 <see cref="ScheduleAutoColumnResize"/>）。
        /// </summary>
        private void OnWizardGridLoadingRow(object sender, DataGridRowEventArgs e)
        {
            e.Row.Header = (e.Row.GetIndex() + 1).ToString();

            if (e.Row.Item is INotifyPropertyChanged row)
            {
                // 行容器会被复用（虚拟化/删行），先摘后挂保证一个项只挂一份
                row.PropertyChanged -= OnWizardRowPropertyChanged;
                row.PropertyChanged += OnWizardRowPropertyChanged;
            }
        }

        /// <summary>行容器被回收时摘掉属性监听，与 LoadingRow 成对，避免泄漏。</summary>
        private void OnWizardGridUnloadingRow(object sender, DataGridRowEventArgs e)
        {
            if (e.Row.Item is INotifyPropertyChanged row)
            {
                row.PropertyChanged -= OnWizardRowPropertyChanged;
            }
        }

        private void OnWizardRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            // 属性名为 null 是整个对象重置；集合级增删 WPF 自己会重算。这里只管「同一行的内容变了」
            if (sender is null || e.PropertyName is null)
            {
                return;
            }

            ScheduleAutoColumnResize(sender);
        }

        // 待重算的行（多个属性同时变也只排一次队）
        private readonly HashSet<object> _autoResizePendingRows = [];
        private bool _autoResizeScheduled;

        private void ScheduleAutoColumnResize(object row)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => ScheduleAutoColumnResize(row)));
                return;
            }

            _autoResizePendingRows.Add(row);
            if (_autoResizeScheduled)
            {
                return;
            }

            _autoResizeScheduled = true;
            // 属性通知可能发生在绑定写入过程中（正处布局/绑定阶段），改列宽要等这一帧过掉
            Dispatcher.BeginInvoke(new Action(RunAutoColumnResize), DispatcherPriority.Background);
        }

        private void RunAutoColumnResize()
        {
            _autoResizeScheduled = false;
            if (_autoResizePendingRows.Count == 0)
            {
                return;
            }

            _autoResizePendingRows.Clear();
            RefreshAutoColumnWidths(TestItemsGrid);
            RefreshAutoColumnWidths(CalculationsGrid);
        }

        /// <summary>
        /// 强制 WPF 重算 Auto 列宽：把 MaxWidth 一去一回（已是 +∞ 的先落一个足够大的有限值，保证两次赋值都是真变化）。
        /// 实测口径（12 列复刻 + 溢出态）：改 Width（Auto↔SizeToHeader）、InvalidateMeasure、Items.Refresh、列重建都重算不动，
        /// 只有 Min/MaxWidth 变化会触发；MaxWidth 一去一回不需要中间布局，重算覆盖所有行（含被垂直虚化没 realized 的行）。
        /// 已知副作用：溢出态下列宽只增不减（内容改短要收窄须重建列），长文本仍靠 MaxWidth + 省略号 + ToolTip 兜底。
        /// 参数类型写全名：本工程同时引 WinForms，裸 DataGrid 会在两个 DataGrid 间二义（CS0104）。
        /// </summary>
        private static void RefreshAutoColumnWidths(System.Windows.Controls.DataGrid grid)
        {
            foreach (var column in grid.Columns)
            {
                if (column.Width.UnitType != DataGridLengthUnitType.Auto)
                {
                    continue;
                }

                var max = column.MaxWidth;
                column.MaxWidth = double.IsPositiveInfinity(max) ? 10000 : double.PositiveInfinity;
                column.MaxWidth = max;
            }
        }

        /// <summary>力矩范围单元格双击：与单元格内小按钮共用 VM 命令。</summary>
        private void OnTorqueRangeCellClick(object sender, MouseButtonEventArgs e)
            => HandleRangeCellDoubleClick(sender, e, isTorque: true);

        /// <summary>角度范围单元格双击（同上）。</summary>
        private void OnAngleRangeCellClick(object sender, MouseButtonEventArgs e)
            => HandleRangeCellDoubleClick(sender, e, isTorque: false);

        /// <summary>计算项选取范围单元格双击：与单元格内小按钮共用 VM 命令。</summary>
        private void OnSelectRangeCellClick(object sender, MouseButtonEventArgs e)
            => HandleCalcRangeCellDoubleClick(sender, e, isSelect: true);

        /// <summary>计算项判定范围单元格双击（同上）。</summary>
        private void OnJudgeRangeCellClick(object sender, MouseButtonEventArgs e)
            => HandleCalcRangeCellDoubleClick(sender, e, isSelect: false);

        /// <summary>
        /// 计算项范围单元格双击入口：ClickCount==2 时执行 VM 的范围编辑命令（命令再模态打开编辑器并写回）。
        /// 与测试项范围列同一口径：走 ClickCount==2、不用 InputBinding（Freezable 不在可视树、拿不到 DataGrid 的 DataContext）。
        /// </summary>
        private void HandleCalcRangeCellDoubleClick(object sender, MouseButtonEventArgs e, bool isSelect)
        {
            if (e.ClickCount != 2
                || sender is not FrameworkElement { DataContext: GraphTableCalculationRow row }
                || DataContext is not GraphCreationWizardViewModel viewModel)
            {
                return;
            }

            ICommand command = isSelect ? viewModel.EditSelectRangeCommand : viewModel.EditJudgeRangeCommand;
            if (command.CanExecute(row))
            {
                command.Execute(row);
            }

            e.Handled = true;
        }

        /// <summary>
        /// 范围单元格双击入口：ClickCount==2 时执行 VM 的范围编辑命令（命令再模态打开编辑器并写回）。
        /// 不用 MouseBinding：InputBinding 是 Freezable、不在可视树里，拿不到 DataGrid 的 DataContext。
        /// </summary>
        private void HandleRangeCellDoubleClick(object sender, MouseButtonEventArgs e, bool isTorque)
        {
            if (e.ClickCount != 2
                || sender is not FrameworkElement { DataContext: GraphTableTestItemRow row }
                || DataContext is not GraphCreationWizardViewModel viewModel)
            {
                return;
            }

            ICommand command = isTorque ? viewModel.EditTorqueRangeCommand : viewModel.EditAngleRangeCommand;
            if (command.CanExecute(row))
            {
                command.Execute(row);
            }

            e.Handled = true;
        }

        /// <summary>
        /// 计算项表达式单元格双击：与单元格内小按钮共用 VM 命令（命令再模态打开表达式编辑器并回写 Tokens）。
        /// 同范围列走 ClickCount==2，不用 InputBinding（Freezable 不在可视树、拿不到 DataGrid 的 DataContext）。
        /// </summary>
        private void OnCalcExpressionCellClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2
                || sender is not FrameworkElement { DataContext: GraphTableCalculationRow row }
                || DataContext is not GraphCreationWizardViewModel viewModel)
            {
                return;
            }

            ICommand command = viewModel.EditCalculationExpressionCommand;
            if (command.CanExecute(row))
            {
                command.Execute(row);
            }

            e.Handled = true;
        }

        /// <summary>
        /// 表格内常驻数值框的滚轮兜底（HandyControl NumericUpDown 悬停即响应滚轮）：
        /// 数值框没有键盘焦点时把滚轮交回表格滚动，避免「想滚一行却改了一个数」；
        /// 已在框内输入时（键盘焦点在框内）保留原生行为——滚轮依旧是调数值。
        /// </summary>
        private void OnGridNumberWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not UIElement element || element.IsKeyboardFocusWithin)
            {
                return;
            }

            e.Handled = true;

            DependencyObject? current = element;
            while (current is not null && current is not ScrollViewer)
            {
                current = VisualTreeHelper.GetParent(current);
            }

            if (current is ScrollViewer scrollViewer)
            {
                scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - (e.Delta / 120.0 * 48.0));
            }
        }
    }
}
