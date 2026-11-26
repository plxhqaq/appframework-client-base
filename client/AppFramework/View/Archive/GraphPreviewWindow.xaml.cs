using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Model;
using AppFramework.View.Archive.Controls;
using AppFramework.ViewModels.Archive;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Primitives;
// 别名：WinForms 隐式 using 也有 MenuItem，右键菜单项必须定向到 WPF 控件类型
using MenuItem = System.Windows.Controls.MenuItem;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 全局测试预览窗口（非模态）：上画布（只读、同编辑页外壳）显示运行态，下图表画各节点产出。
    /// 图表是 ScottPlot 命令式 API，VM 只产出 <see cref="PreviewChartData"/> 指令集，逐层落地全在本类完成；
    /// 关窗时停掉 VM 的防抖计时器并解绑图/节点事件，避免已关窗口被编辑链一直持有。
    /// </summary>
    public partial class GraphPreviewWindow : AppFramework.UI.Controls.AntWindow
    {
        private GraphPreviewViewModel? _viewModel;
        private bool _redrawScheduled;

        public GraphPreviewWindow()
        {
            InitializeComponent();
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;
            // 点画布之外的空白区域（下图表/空白面板/状态栏）时收起节点悬浮卡：画布只收得到落在自己身上的点击
            PreviewMouseDown += OnWindowPreviewMouseDown;
            // 节点卡悬浮卡属独立 HWND：宿主窗失活时必须收起，故把激活态透传给节点
            Activated += OnWindowActivated;
            Deactivated += OnWindowDeactivated;
        }

        /// <summary>
        /// 打开预览页（Owner 由调用方设置）：VM 复用编辑器的图副本，Show 后立即按当前状态画一次。
        /// </summary>
        public void ShowFor(GraphEditorViewModel editor)
        {
            GraphPreviewViewModel viewModel = new(editor);
            // 导出要抓「当前看到的图」：截图必须在 UI 线程取，由窗口挂给 VM
            viewModel.ChartImageProvider = () => Chart.GetChartImagePng();
            // 双击节点 / 悬浮卡按钮开编辑大窗属视图职责，与图表重绘一样由窗口挂给 VM
            viewModel.RequestedNodeEditor = OpenNodeEditor;
            // 保存与「退出时是否提示」都以档案页为准：预览页改的就是它的编辑副本
            if (App.RootServiceProvider?.GetService<ArchiveSettingViewModel>() is { } archive)
            {
                viewModel.AttachArchive(archive);
            }
            viewModel.ChartInvalidated += OnChartInvalidated;
            _viewModel = viewModel;
            DataContext = viewModel;

            Show();
            Redraw();
        }

        #region 画布交互（预览页只读，只保留视图操作与双击开编辑大窗）

        /// <summary>
        /// 打开节点编辑大窗（画布双击与悬浮卡按钮共用）：每次向 DI 取新实例，编辑即写入图副本。
        /// Owner 必须取本窗：借用编辑页的打开回调时 Owner 是编辑页宿主窗，模态大窗会被
        /// 非模态的预览窗盖在后面，表象就是「双击没反应」。
        /// </summary>
        private void OpenNodeEditor(PreviewNodeViewModel node)
        {
            try
            {
                NodeEditorWindow? window = App.RootServiceProvider?.GetRequiredService<NodeEditorWindow>();
                if (window is null)
                {
                    return;
                }

                window.Owner = this;
                window.ShowFor(node.Node);
            }
            catch (Exception ex)
            {
                AppFramework.Core.LogHelper.AppLogger.Error(
                    $"Failed to open node editor from preview: {ex.Message}", ex, category: LogCategory.UserAction);
                // 开窗失败若只进日志，用户只能看到「双击没反应」，同步弹窗便于定位
                AppFramework.UI.Controls.AntMessageBox.Show(
                    ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>画布右键菜单：缩放档位（Tag 即目标倍率）。</summary>
        private void OnCanvasZoomMenuClick(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string text } &&
                double.TryParse(text, out double zoom) &&
                zoom > 0)
            {
                PreviewCanvas.Zoom = zoom;
            }
        }

        /// <summary>画布右键菜单：适配视图（内容居中铺满）。</summary>
        private void OnCanvasFitViewClick(object sender, RoutedEventArgs e) => PreviewCanvas.FitToView();

        /// <summary>双击节点：与悬浮卡按钮同一条路径，打开编辑页的节点编辑大窗（改完自动重跑）。</summary>
        private void OnCanvasNodeActivated(object sender, object node)
        {
            if (node is PreviewNodeViewModel preview)
            {
                // ReactiveCommand.Execute 只是返回可观察序列，不订阅就不会执行（表象是双击静默无响应）；
                // 命令体内部已捕获异常，这里不必再兜 Observable 的 OnError。
                preview.OpenEditorCommand.Execute(RxVoid.Default).Subscribe();
            }
        }

        /// <summary>
        /// Ctrl/Shift + 点击节点：把该节点加入/移出聚焦集合（多锚点）。
        /// 普通点击仍只走控件的选中（固定悬浮卡），不会意外把已聚焦的图表顶掉。
        /// </summary>
        private void OnCanvasNodeSelectionToggled(object? sender, object node)
        {
            if (node is PreviewNodeViewModel preview)
            {
                _viewModel?.ToggleFocusNode(preview);
            }
        }

        private void OnWindowActivated(object? sender, EventArgs e) => _viewModel?.SetWindowActive(true);

        private void OnWindowDeactivated(object? sender, EventArgs e) => _viewModel?.SetWindowActive(false);

        /// <summary>
        /// 点画布之外的空白区域（下图表/空白面板/状态栏）时收起节点悬浮卡。
        /// 四类点击该不该插手统一由 <see cref="CanvasOutsideClick"/> 判定（与编辑页同一口径）：
        /// 画布内的点击交还画布、弹出层一律忽略、操作型控件一律忽略，其余才是「点画布外」。
        /// </summary>
        private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_viewModel?.SelectedNode is null)
            {
                return;
            }

            if (!CanvasOutsideClick.ShouldDismiss(e.OriginalSource, PreviewCanvas, this))
            {
                return;
            }

            // 立即收起卡片（不能延后——延到 MouseUp 之后同样是「点了按钮才收」的错误顺序）
            _viewModel.SelectedNode = null;
        }

        #endregion

        #region 重绘

        private void OnChartInvalidated(object? sender, EventArgs e) => ScheduleRedraw();

        /// <summary>
        /// 合并同一轮内的多次失效通知（防抖重跑与聚焦切换可能连续触发），只排一次重绘。
        /// </summary>
        private void ScheduleRedraw()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ScheduleRedraw));
                return;
            }

            if (_redrawScheduled)
            {
                return;
            }

            _redrawScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _redrawScheduled = false;
                Redraw();
            }));
        }

        /// <summary>
        /// 全量重画：清曲线（控件连带清叠加线与区间带）与标点 → 逐层落地指令集 → 套用视图范围。
        /// 绘制顺序即遮挡顺序：曲线 → 区间带 → 叠加线 → 标点。
        /// 聚焦时 VM 只产出锚点集合内各节点的图元并给出合并后的 X 区间；未聚焦时不产出区间带、视图适配全部。
        /// </summary>
        private void Redraw()
        {
            if (_viewModel is null)
            {
                return;
            }

            PreviewChartData data = _viewModel.BuildChartData();

            Chart.ClearCurves();
            Chart.ClearMarkers();

            foreach (PreviewCurveLine line in data.Curves)
            {
                Chart.SetCurve(line.Key, line.X, line.Y, line.Color, line.Label, line.Dashed);
            }

            foreach (PreviewXSpan span in data.XSpans)
            {
                Chart.SetHorizontalSpan(span.Key, span.X1, span.X2, span.Color);
            }

            foreach (PreviewYSpan span in data.YSpans)
            {
                Chart.SetVerticalSpan(span.Key, span.Y1, span.Y2, span.Color);
            }

            foreach (PreviewLineMark mark in data.Lines)
            {
                if (mark.Horizontal)
                {
                    Chart.SetHorizontalLine(mark.Key, mark.Value, mark.Color, mark.Label, mark.Dashed);
                }
                else
                {
                    Chart.SetVerticalLine(mark.Key, mark.Value, mark.Color, mark.Label, mark.Dashed);
                }
            }

            foreach (PreviewMarkerPoint marker in data.Markers)
            {
                Chart.SetMarker(marker.Key, marker.X, marker.Y, marker.Label, marker.Color,
                    marker.LabelColor, marker.ShowLabel, marker.Visible);
            }

            // 视图范围：聚焦模式按节点 X 区间裁剪（Y 自适应），否则适配全部
            if (data.FocusXMin is { } focusXMin && data.FocusXMax is { } focusXMax)
            {
                Chart.SetViewLimits(focusXMin, focusXMax);
            }
            else
            {
                Chart.AutoAxis();
            }

            Chart.QueueRender();
        }

        #endregion

        #region 关窗清理

        /// <summary>
        /// 关窗前确认：预览页与数据链页共用同一份编辑副本，这里改的参数不保存就等于放弃，
        /// 而窗口非模态、右上角一关就走，所以必须先问一句。保存失败（重名/文件占用）留在页面上。
        /// 另外：批量导出正在跑时也先问一句——关窗会 Dispose 抽屉 VM、取消批次，正在写盘的那条被硬切断，
        /// 用户看到的表现是“导出莫名其妙少了几条”，必须让他自己决定中断还是等一下。
        /// </summary>
        private void OnWindowClosing(object? sender, CancelEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (_viewModel.BatchExport.IsBusy && !ConfirmInterruptBatchExport())
            {
                e.Cancel = true;
                return;
            }

            if (!_viewModel.HasUnsavedChanges)
            {
                return;
            }

            MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                LanguageManager.Instance["PRV_CloseSaveConfirm"],
                LanguageManager.Instance["PRV_Title"],
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            switch (result)
            {
                case MessageBoxResult.Yes:
                    // 保存失败（名称冲突/磁盘占用等）不关窗：错误提示已经弹出，用户可改名或重试
                    if (!_viewModel.SaveArchiveNow())
                    {
                        e.Cancel = true;
                    }
                    break;
                case MessageBoxResult.No:
                    break;
                default:
                    e.Cancel = true;
                    break;
            }
        }

        /// <summary>
        /// 批量导出执行中的关窗确认：是 = 允许关（关窗后 VM 会取消批次，已写出的条目保留），
        /// 否 = 留在预览页等它跑完。只在实际有批次在跑（IsBusy）时才会被调到。
        /// </summary>
        private static bool ConfirmInterruptBatchExport()
        {
            MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                LanguageManager.Instance["PRV_CloseBatchBusyConfirm"],
                LanguageManager.Instance["PRV_Title"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            return result == MessageBoxResult.Yes;
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            Closing -= OnWindowClosing;
            Closed -= OnWindowClosed;
            PreviewMouseDown -= OnWindowPreviewMouseDown;
            Activated -= OnWindowActivated;
            Deactivated -= OnWindowDeactivated;
            if (_viewModel is not null)
            {
                _viewModel.ChartInvalidated -= OnChartInvalidated;
                _viewModel.Dispose();
                _viewModel = null;
            }
        }

        #endregion
    }
}
