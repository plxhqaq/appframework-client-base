using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AppFramework.Core.LogHelper.Model;
using AppFramework.View.Archive.Controls;
using AppFramework.ViewModels.Archive;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Primitives;
// 别名：避开 AppFramework.Core.LogHelper 命名空间与同名类的查找歧义
using AppLogger = AppFramework.Core.LogHelper.AppLogger;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// GraphEditorView.xaml 的交互逻辑：画布自身的鼠标交互（缩放/平移/节点拖动/端口拉线/点选）
    /// 已收进 <see cref="GraphCanvasView"/>，本类只保留页面级职责——
    /// 工具箱条目拖拽到落点建节点、双击工具箱条目快速添加、输出管理面板拖动排序、
    /// Delete/Ctrl+Z/F/Esc 快捷键、节点编辑大窗与创建向导开窗、色板管理，
    /// 以及把控件抛回的坐标/建连请求/悬浮卡反向请求接回 VM（VM 不依赖 View 类型）。
    /// </summary>
    public partial class GraphEditorView
    {
        /// <summary>工具箱拖拽 payload 格式（ToolOptionViewModel 实例）</summary>
        private const string ToolDragFormat = "AppFramework.GraphTool";

        /// <summary>数据源拖拽 payload 格式（输入曲线键字符串）</summary>
        private const string SourceDragFormat = "AppFramework.GraphSource";

        /// <summary>工具箱拖拽按下起点（超位移阈值才启动 DoDragDrop，不影响单击/双击）</summary>
        private Point _toolboxDragStartPoint;

        /// <summary>工具箱拖拽按下的条目 payload（ToolOptionViewModel / CurveOptionViewModel）</summary>
        private object? _toolboxDragPayload;

        /// <summary>测试预览窗口（非模态，同一编辑器只保留一个实例；关闭后置空）</summary>
        private GraphPreviewWindow? _previewWindow;

        public GraphEditorView()
        {
            InitializeComponent();
            DataContextChanged += OnViewDataContextChanged;
            Loaded += OnViewLoaded;
            Unloaded += OnViewUnloaded;
        }

        #region 宿主窗接线（激活态同步 + 点画布外收起悬浮卡）

        /// <summary>已挂钩 Activated/Deactivated/PreviewMouseDown 的宿主窗（避免重复订阅）</summary>
        private Window? _hostWindow;

        /// <summary>
        /// View 载入时定位宿主窗并订阅激活/失活与窗口级按下事件：
        /// 失活中一律把当前图上所有节点的 <c>IsWindowActive</c> 写 false，悬浮卡片触发器会同
        /// <c>IsEditorOpen</c> 一样自动隐退（避免 Popup 独立 HWND 遮住其他应用）；重新激活后写 true，
        /// 处于选中态的卡片自然重入。
        /// 窗口级 <c>PreviewMouseDown</c> 用来收起「点了画布外其它区域」后残留的选中卡片，
        /// 判定口径与预览页同一个 <see cref="CanvasOutsideClick"/>。
        /// </summary>
        private void OnViewLoaded(object sender, RoutedEventArgs e)
        {
            if (_hostWindow is not null)
            {
                return;
            }

            _hostWindow = Window.GetWindow(this);
            if (_hostWindow is null)
            {
                return;
            }

            _hostWindow.Activated += OnHostWindowActivated;
            _hostWindow.Deactivated += OnHostWindowDeactivated;
            _hostWindow.PreviewMouseDown += OnHostWindowPreviewMouseDown;
            // 载入时宿主窗默认已为前台；若实际不是（例如设计器下），会在首次 Deactivated 时自动补上 false
            SetNodesWindowActive(_hostWindow.IsActive);
        }

        /// <summary>View 卸载时反订，避免 Tab 切换时旧 VM 集合被新窗反复射干。</summary>
        private void OnViewUnloaded(object sender, RoutedEventArgs e)
        {
            if (_hostWindow is null)
            {
                return;
            }

            _hostWindow.Activated -= OnHostWindowActivated;
            _hostWindow.Deactivated -= OnHostWindowDeactivated;
            _hostWindow.PreviewMouseDown -= OnHostWindowPreviewMouseDown;
            _hostWindow = null;
        }

        private void OnHostWindowActivated(object? sender, EventArgs e) => SetNodesWindowActive(true);

        private void OnHostWindowDeactivated(object? sender, EventArgs e) => SetNodesWindowActive(false);

        /// <summary>
        /// 点画布外（工具箱、工具栏、步骤提示条、输出管理面板以至上层页签的空白处）时收起节点悬浮卡：
        /// 画布的鼠标事件只覆盖画布自身，落在其它区域的点击没人处理，节点一直是选中态、卡片就一直挂着。
        /// <para>
        /// 为何要判 <see cref="IsVisible"/>：本 View 是档案页内嵌视图，宿主窗还是主窗，
        /// 切到其它页签后（View 并未 Unload，只是隐藏）不该替别的页面清选中。
        /// </para>
        /// </summary>
        private void OnHostWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsVisible || _hostWindow is null)
            {
                return;
            }

            if (_subscribedViewModel?.SelectedNode is null)
            {
                return;
            }

            if (!CanvasOutsideClick.ShouldDismiss(e.OriginalSource, GraphCanvasControl, _hostWindow))
            {
                return;
            }

            // 与画布「点空白」同一出口（GraphCanvasView.SetSelection(null, null)）：
            // 节点与连线选中互斥，只清一个会留下半截选中态（工具栏「删除节点」变灰而连线仍高亮）
            _subscribedViewModel.SelectedNode = null;
            _subscribedViewModel.SelectedConnection = null;
        }

        /// <summary>把激活态广播到当前编辑器 VM 的全部节点；不拿当前 VM 直接写回是因为 Popup 的 DataContext 就是节点 VM。</summary>
        private void SetNodesWindowActive(bool active)
        {
            if (_subscribedViewModel is null)
            {
                return;
            }

            foreach (GraphNodeViewModel node in _subscribedViewModel.Nodes)
            {
                node.IsWindowActive = active;
            }
        }

        #endregion

        #region DataContext 桥接（VM 反向请求 View 开窗/滚动的接线）

        /// <summary>已接线的 VM（DataContext 切换时清空回调，避免重复注册造成泄漏）</summary>
        private GraphEditorViewModel? _subscribedViewModel;

        /// <summary>
        /// DataContext 变化：把 VM 的三个反向请求（打开节点编辑 / 揭示节点 / 打开创建向导）接到本 View 方法上。
        /// 节点属性详情由节点模板的悬浮卡片承载，不依赖 SelectedNode 切列宽。</summary>
        private void OnViewDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_subscribedViewModel is not null)
            {
                _subscribedViewModel.RequestedNodeEditor = null;
                _subscribedViewModel.RequestedRevealNode = null;
                _subscribedViewModel.RequestedOpenWizard = null;
                _subscribedViewModel.RequestedOpenPreview = null;
                _subscribedViewModel = null;
            }

            if (e.NewValue is GraphEditorViewModel vm)
            {
                _subscribedViewModel = vm;
                // 悬浮卡片「打开编辑页」按钮反向请求 View 开窗（VM 不依赖 View 类型）
                vm.RequestedNodeEditor = OpenNodeEditor;
                // 撤销/重做后把恢复处滚到视口中央（同样是 View 职责）
                vm.RequestedRevealNode = RevealNode;
                // 画布左下角悬浮按钮请求开创建向导窗（VM 不依赖 View 类型）
                vm.RequestedOpenWizard = OpenCreationWizard;
                // 工具栏「测试预览」按钮请求开全局预览窗（非模态）
                vm.RequestedOpenPreview = OpenPreview;
            }
        }

        #endregion

        #region 工具箱（拖拽 / 双击添加）

        /// <summary>
        /// 工具箱条目按下：双击立即添加（自己判 ClickCount，不用 Control.MouseDoubleClick
        /// —— 条目模板内有按钮/文本时该事件常被子元素先处理而不再上抛）；
        /// 单击只记录拖拽起点与 payload（超位移阈值才真进 DoDragDrop）。
        /// </summary>
        private void OnToolboxListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            object? payload = FindToolboxPayload(e.OriginalSource as DependencyObject);

            // 落点在条目行尾「+」按钮上时不叠加双击添加（按钮自带单击语义，否则一次建两个节点）
            if (e.ClickCount == 2 && !IsInsideButton(e.OriginalSource as DependencyObject) && TryAddToolboxEntry(payload))
            {
                // 拖拽 payload 清空：否则第二次抬起后的微动会又启动一次拖拽
                _toolboxDragPayload = null;
                e.Handled = true;
                return;
            }

            _toolboxDragPayload = payload;
            _toolboxDragStartPoint = e.GetPosition(null);
        }

        /// <summary>工具箱条目移动：左键按住且超过系统拖拽阈值 → 启动 DoDragDrop</summary>
        private void OnToolboxListPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _toolboxDragPayload is null)
            {
                return;
            }

            Point current = e.GetPosition(null);
            if (Math.Abs(current.X - _toolboxDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(current.Y - _toolboxDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            object payload = _toolboxDragPayload;
            _toolboxDragPayload = null;

            DataObject data = new();
            switch (payload)
            {
                case ToolOptionViewModel:
                    data.SetData(ToolDragFormat, payload);
                    break;
                case CurveOptionViewModel sourceOption:
                    data.SetData(SourceDragFormat, sourceOption.Value);
                    break;
                default:
                    return;
            }

            DragDrop.DoDragDrop(sender as FrameworkElement ?? this, data, DragDropEffects.Copy);
        }

        /// <summary>工具箱条目双击添加（工具 → 建节点，数据源 → 建输入节点）；非可添加条目返回 false</summary>
        private bool TryAddToolboxEntry(object? payload)
        {
            if (DataContext is not GraphEditorViewModel vm)
            {
                return false;
            }

            switch (payload)
            {
                // ReactiveCommand.Execute(TParam) 返回冷可观察序列（每次订阅跑一次执行），
                // 只调用不订阅＝什么都没做；本仓所有代码侧触发命令的写法统一为 Execute(...).Subscribe()
                case ToolOptionViewModel option:
                    vm.AddNodeCommand.Execute(option).Subscribe();
                    return true;
                case CurveOptionViewModel sourceOption:
                    vm.AddSourceCommand.Execute(sourceOption.Value).Subscribe();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>按下点是否落在按钮上（按钮已自带单击行为，不走容器级双击语义）</summary>
        private static bool IsInsideButton(DependencyObject? source)
        {
            // 本文件没 import System.Windows.Controls，ButtonBase 必须全限定（WinForms 有同名类型）
            for (DependencyObject? current = source;
                current is not null;
                current = VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.Primitives.ButtonBase)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>沿视觉树上溯找工具箱条目 DataContext（工具或数据源条目）</summary>
        private static object? FindToolboxPayload(DependencyObject? source)
        {
            for (DependencyObject? current = source;
                current is not null;
                current = VisualTreeHelper.GetParent(current))
            {
                if (current is FrameworkElement { DataContext: ToolOptionViewModel or CurveOptionViewModel } item)
                {
                    return item.DataContext;
                }
            }
            return null;
        }

        #endregion

        #region 画布 Drop（工具箱拖拽落点创建节点）

        /// <summary>拖拽悬停画布：识别工具/数据源 payload → 允许放置（效果回填给控件）</summary>
        private void OnCanvasCanvasDragOver(object? sender, GraphCanvasDropEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(ToolDragFormat) || e.Data.GetDataPresent(SourceDragFormat)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        }

        /// <summary>拖拽放置：按 payload 类型在落点坐标创建节点（落点已由控件换算成画布逻辑坐标）</summary>
        private void OnCanvasCanvasDrop(object? sender, GraphCanvasDropEventArgs e)
        {
            if (DataContext is not GraphEditorViewModel vm)
            {
                return;
            }

            Point position = e.CanvasPosition;
            if (e.Data.GetData(ToolDragFormat) is ToolOptionViewModel option)
            {
                vm.AddNodeAt(option, position.X, position.Y);
                e.Handled = true;
            }
            else if (e.Data.GetData(SourceDragFormat) is string inputKey)
            {
                vm.AddSourceAt(inputKey, position.X, position.Y);
                e.Handled = true;
            }
        }

        #endregion

        #region 输出管理面板（行内勾选 + 双击定位画布节点）

        /// <summary>沿视觉树上溯找排序列表条目 VM</summary>
        private static GraphNodeViewModel? FindOutputSortItem(object? source)
        {
            for (DependencyObject? current = source as DependencyObject;
                current is not null;
                current = VisualTreeHelper.GetParent(current))
            {
                if (current is FrameworkElement { DataContext: GraphNodeViewModel node })
                {
                    return node;
                }
            }
            return null;
        }

        /// <summary>
        /// 事件源是否出自某个勾选控件（CheckBox / RadioButton 都是 ToggleButton 子类）：
        /// 从命中元素上溯到本行 ListBoxItem 容器为止，越出行容器即视为无关（返 false）。
        /// </summary>
        private static bool EventOriginatesFromToggle(object? source)
        {
            for (DependencyObject? current = source as DependencyObject;
                current is not null and not System.Windows.Controls.ListBoxItem;
                current = VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.Primitives.ToggleButton)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 曲线输出行（输出管理第四段）按下：双击 = 选中该节点并把画布滚动到视口中央
        /// （与撤销定位同一个 RevealNode 通道；本段不参与拖动，故无需位移阈值判定）。
        /// 事件源落在色板下拉/勾选框上时不响应：那一下双击是在改行内控件，不该顺手把视图移开。
        /// </summary>
        private void OnCurveOutputListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2
                || EventOriginatesFromToggle(e.OriginalSource)
                || FindOutputSortItem(e.OriginalSource) is not { } node
                || DataContext is not GraphEditorViewModel vm)
            {
                return;
            }

            vm.SelectedNode = node;
            vm.SelectedConnection = null;
            RevealNode(node.Id);
            e.Handled = true;
        }

        #endregion

        #region 画布事件（控件把交互结果抛回页面）

        /// <summary>
        /// 控件完成节点拖动：写回逻辑坐标（画布接口坐标只读，写回是页面职责），越界由 VM 扩画布。
        /// </summary>
        private void OnCanvasNodeMoved(object? sender, GraphCanvasNodeMovedEventArgs e)
        {
            if (e.Node is not GraphNodeViewModel node || DataContext is not GraphEditorViewModel vm)
            {
                return;
            }

            node.EditorX = e.X;
            node.EditorY = e.Y;
            vm.EnsureCanvasFits(node.EditorX + GraphConnectionViewModel.NodeWidth,
                node.EditorY + GraphConnectionViewModel.NodeHeight);
        }

        /// <summary>节点双击（控件已先写入选中）：打开节点编辑大窗</summary>
        private void OnCanvasNodeActivated(object? sender, object e)
        {
            if (e is GraphNodeViewModel node && DataContext is GraphEditorViewModel vm)
            {
                vm.SelectedNode = node;
                vm.SelectedConnection = null;
                OpenNodeEditor(node);
            }
        }

        /// <summary>节点拖动开始：暂存「改动前」结构（一次拖动 = 一步撤销）</summary>
        private void OnCanvasNodeDragStarted(object? sender, object e)
        {
            if (DataContext is GraphEditorViewModel vm)
            {
                vm.BeginStructureGesture();
            }
        }

        /// <summary>节点拖动结束：确有位移才把暂存的改动前快照入栈（点选不产生空步骤）</summary>
        private void OnCanvasNodeDragCompleted(object? sender, object? e)
        {
            if (DataContext is GraphEditorViewModel vm)
            {
                vm.CommitStructureGesture();
            }
        }

        /// <summary>端口拖到目标节点松手：交给 VM 校验建连，失败原因回填给控件转状态栏提示</summary>
        private void OnCanvasConnectionRequested(object? sender, GraphCanvasConnectionEventArgs e)
        {
            if (DataContext is GraphEditorViewModel vm)
            {
                e.ErrorText = vm.TryConnect(e.FromNodeId, e.ToNodeId);
            }
        }

        /// <summary>控件提示（建连失败原因等）：落到画布底部状态条</summary>
        private void OnCanvasStatusMessage(object? sender, string e)
        {
            StatusText.Text = e;
        }

        #endregion

        #region 开窗（节点编辑大窗 / 测试预览窗 / 创建向导）

        /// <summary>
        /// 打开节点编辑大窗（画布双击与概览面板按钮共用）：每次向 DI 取新实例，
        /// 窗口直接把该节点的 <see cref="GraphNodeViewModel"/> 作为 DataContext，编辑即写入图副本。
        /// </summary>
        private void OpenNodeEditor(GraphNodeViewModel? node)
        {
            if (node is null)
            {
                return;
            }

            try
            {
                NodeEditorWindow? window = App.RootServiceProvider?.GetRequiredService<NodeEditorWindow>();
                if (window is null)
                {
                    return;
                }

                window.Owner = Window.GetWindow(this);
                // 同节点悬浮卡片与编辑大窗互斥：开窗后卡片隐退，关窗后恢复（跟随选中态）。
                // AddTransient 窗口每次均新建、不重复挂钩；窗实例与节点 VM 同生命周期销毁。
                node.IsEditorOpen = true;
                window.Closed += (_, __) => node.IsEditorOpen = false;
                window.ShowFor(node);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to open node editor: {ex.Message}", ex, category: LogCategory.UserAction);
                // 开窗失败若只进日志，用户只能看到"双击没反应"，同步到画布状态条便于定位
                StatusText.Text = ex.Message;
            }
        }

        /// <summary>
        /// 打开测试预览窗口（工具栏「测试预览」按钮触发）：非模态、单实例复用——
        /// 预览窗开着时可继续在画布上改图，改完回预览窗即自动重跑。
        /// </summary>
        private void OpenPreview()
        {
            if (DataContext is not GraphEditorViewModel vm)
            {
                return;
            }

            // 单实例：已开着则激活（图与节点引用同源，无需重建数据上下文）
            if (_previewWindow is { IsLoaded: true })
            {
                _previewWindow.Activate();
                return;
            }

            try
            {
                GraphPreviewWindow? window = App.RootServiceProvider?.GetRequiredService<GraphPreviewWindow>();
                if (window is null)
                {
                    return;
                }

                window.Owner = Window.GetWindow(this);
                _previewWindow = window;
                window.Closed += (_, __) => _previewWindow = null;
                window.ShowFor(vm);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to open graph preview: {ex.Message}", ex, category: LogCategory.UserAction);
                StatusText.Text = ex.Message;
            }
        }

        /// <summary>
        /// 打开数据链创建向导（画布左下角悬浮按钮触发）：每次向 DI 取新实例，
        /// 把当前编辑器 VM 交向导复用其建链接缝；与 <see cref="OpenNodeEditor"/> 同款开窗与失败可见性口径。
        /// </summary>
        private void OpenCreationWizard()
        {
            if (DataContext is not GraphEditorViewModel vm)
            {
                return;
            }

            try
            {
                GraphCreationWizardWindow? window = App.RootServiceProvider?.GetRequiredService<GraphCreationWizardWindow>();
                if (window is null)
                {
                    return;
                }

                window.Owner = Window.GetWindow(this);
                window.ShowFor(vm);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to open graph creation wizard: {ex.Message}", ex, category: LogCategory.UserAction);
                StatusText.Text = ex.Message;
            }
        }

        #endregion

        #region 连线选中与删除

        /// <summary>
        /// Delete 键删除选中项 + Ctrl+Z / Ctrl+Y（含 Ctrl+Shift+Z）撤销重做。
        /// 挂在 UserControl 而不是画布：焦点在面板输入框/工具箱列表之间来回切换，
        /// 只有页面根能保证在键盘路由上；正在输入文本时不得抢键（会误删节点、误吃掉文字撤销）。
        /// </summary>
        private void OnViewPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not GraphEditorViewModel vm)
            {
                return;
            }

            // 焦点在文本类控件上时，Delete/Ctrl+Z 属于编辑行为，不触发图操作
            // （本文件没 import System.Windows.Controls，必须全限定：裸写 TextBox/ComboBox 会被解析成 WinForms 同名类型）
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox
                or System.Windows.Controls.ComboBox
                or System.Windows.Controls.PasswordBox)
            {
                return;
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key is Key.Z or Key.Y)
            {
                // 栈空时命令不可用（工具栏按钮置灰、快捷键不动图）；
                // ReactiveCommand 的 CanExecute/Execute 是 ICommand 显式接口实现，须经接口调用
                ICommand command = e.Key == Key.Z ? vm.UndoCommand : vm.RedoCommand;
                if (command.CanExecute(RxVoid.Default))
                {
                    command.Execute(RxVoid.Default);
                    e.Handled = true;
                }
                return;
            }

            // F：有可用选中（选中项不是当前锚点）则聚焦到选中；否则已在聚焦中即退出
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (vm.CanFocusSelection)
                {
                    vm.FocusSelection();
                    e.Handled = true;
                }
                else if (vm.IsFocusMode)
                {
                    vm.ExitFocus();
                    e.Handled = true;
                }
                return;
            }

            // Esc：只退出聚焦，不动选中（退出后还能顺着检查器看同一节点的详情）
            if (e.Key == Key.Escape && vm.IsFocusMode)
            {
                vm.ExitFocus();
                e.Handled = true;
                return;
            }

            if (e.Key != Key.Delete)
            {
                return;
            }

            // 同工具箱双击：Execute 返回冷流，必须订阅才真正执行
            if (vm.SelectedConnection is not null)
            {
                vm.DisconnectCommand.Execute(vm.SelectedConnection).Subscribe();
                e.Handled = true;
            }
            else if (vm.SelectedNode is not null)
            {
                vm.RemoveNodeCommand.Execute(vm.SelectedNode).Subscribe();
                e.Handled = true;
            }
        }

        #endregion

        #region 画布缩放（Ctrl+滚轮 / 右键菜单）

        /// <summary>右键菜单「自适应显示」：把视口缩放到全部节点可见（缩放与居中由画布控件执行）</summary>
        private void OnFitToViewClick(object sender, RoutedEventArgs e) => GraphCanvasControl.FitToView();

        #endregion

        #region 撤销/重做定位

        /// <summary>
        /// 把节点滚到视口中央（撤销/重做与输出管理双击定位共用）：滚动由画布控件执行，页面不碰视口偏移。
        /// </summary>
        private void RevealNode(string? nodeId) => GraphCanvasControl.RevealNode(nodeId);

        /// <summary>
        /// 打开色板管理窗：增删改统一命名色板，确定后各处颜色下拉随版本递增重建。
        /// </summary>
        private void OnManagePaletteClick(object sender, RoutedEventArgs e)
        {
            ColorPaletteEditorLauncher.Edit();
        }

        /// <summary>
        /// 工具箱显隐按钮：翻转分隔条的面板可见状态（与分隔条单击共用同一 IsPanelVisible，
        /// 由 SideBarSplitterControl 以动画收/放 ToolboxPanel 宽度）。
        /// </summary>
        private void OnToggleToolboxClick(object sender, RoutedEventArgs e)
        {
            ToolboxSplitter.IsPanelVisible = !ToolboxSplitter.IsPanelVisible;
        }

        #endregion
    }
}
