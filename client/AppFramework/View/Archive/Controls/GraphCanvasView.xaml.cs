using System.Collections;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AppFramework.ViewModels.Archive;
// 别名：本工程全局引入 WinForms / System.Drawing，下列同名类型会报 CS0104
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using IDataObject = System.Windows.IDataObject;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;
using Point = System.Windows.Point;
using UserControl = System.Windows.Controls.UserControl;

namespace AppFramework.View.Archive.Controls
{
    /// <summary>
    /// 数据链画布控件（编辑页与测试预览页共用）：画布容器 + 缩放/平移/拖动/连线交互 + 节点卡外壳。
    /// </summary>
    /// <remarks>
    /// 为什么把画布从 <c>GraphEditorView</c> 抽出来：预览页要「直接复用数据链画布的显示」，
    /// 复制一份必然两张脸各自漂移。抽出后两页共用同一份卡片模板与几何口径，差异只剩页面注入的两个模板。
    ///
    /// 三条必须守住的实现点（改之前先读）：
    /// 1. 交互挂在 ScrollViewer 而不是 Canvas：缩放后 Canvas 比视口小时 ScrollViewer 会居中它，
    ///    四周空白不属于 Canvas —— 挂 Canvas 会导致那里右键没菜单、Ctrl+滚轮不缩放、也拖不动；
    /// 2. 节点坐标在接口上只读：拖动只抛 <see cref="NodeMoved"/>，由页面决定是否写回。
    ///    预览页与编辑页共用同一份图数据，画布直写坐标会让预览页拖动改掉编辑页布局；
    /// 3. 节点拖动一律跳过按钮命中：卡片扩展槽里可能放导入/开关按钮，
    ///    Thumb 抢先捕获会让按钮点不动。
    /// </remarks>
    public partial class GraphCanvasView : UserControl
    {
        #region 依赖属性

        /// <summary>节点集合（元素实现 <see cref="IGraphCanvasNode"/>）</summary>
        public static readonly DependencyProperty NodesProperty = DependencyProperty.Register(
            nameof(Nodes), typeof(IEnumerable), typeof(GraphCanvasView),
            new PropertyMetadata(null, OnNodesChanged));

        /// <summary>连线集合（元素实现 <see cref="IGraphCanvasEdge"/>）</summary>
        public static readonly DependencyProperty ConnectionsProperty = DependencyProperty.Register(
            nameof(Connections), typeof(IEnumerable), typeof(GraphCanvasView), new PropertyMetadata(null));

        /// <summary>画布逻辑宽度（节点越界由页面按需扩展）</summary>
        public static readonly DependencyProperty CanvasWidthProperty = DependencyProperty.Register(
            nameof(CanvasWidth), typeof(double), typeof(GraphCanvasView), new PropertyMetadata(1600d));

        /// <summary>画布逻辑高度</summary>
        public static readonly DependencyProperty CanvasHeightProperty = DependencyProperty.Register(
            nameof(CanvasHeight), typeof(double), typeof(GraphCanvasView), new PropertyMetadata(1400d));

        /// <summary>缩放倍率（滚轮/右键菜单/自适应都走它；双向绑定到页面 VM）</summary>
        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
            nameof(Zoom), typeof(double), typeof(GraphCanvasView),
            new FrameworkPropertyMetadata(1d,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, null, CoerceZoom));

        /// <summary>当前选中节点（点选写回；双向绑定到页面 VM）</summary>
        public static readonly DependencyProperty SelectedNodeProperty = DependencyProperty.Register(
            nameof(SelectedNode), typeof(object), typeof(GraphCanvasView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>当前选中连线（点选写回）</summary>
        public static readonly DependencyProperty SelectedConnectionProperty = DependencyProperty.Register(
            nameof(SelectedConnection), typeof(object), typeof(GraphCanvasView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>
        /// 布局是否可编辑（默认 false）：true 时允许拖动节点与端口拉线，false 时只看不碰。
        /// 预览页布局只读，避免改动画布位置影响编辑页。
        /// </summary>
        public static readonly DependencyProperty IsLayoutEditableProperty = DependencyProperty.Register(
            nameof(IsLayoutEditable), typeof(bool), typeof(GraphCanvasView), new PropertyMetadata(false));

        /// <summary>
        /// 是否允许 Ctrl/Shift + 点击切换节点（默认 false）。
        /// 打开后点选仍会选中该节点（悬浮卡固定），同时抛 <see cref="NodeSelectionToggled"/> 让页面叠加多选语义；
        /// 编辑页不设置该属性，点选行为与以前完全一致。
        /// </summary>
        public static readonly DependencyProperty MultiSelectToggleEnabledProperty = DependencyProperty.Register(
            nameof(MultiSelectToggleEnabled), typeof(bool), typeof(GraphCanvasView), new PropertyMetadata(false));

        /// <summary>
        /// 标题条右侧扩展槽模板（页面注入）。
        /// 模板经 <see cref="NodeExtensionTemplateResourceKey"/> 写到控件资源里、卡片内用 DynamicResource 取：
        /// 悬浮卡的 Popup.Child 是独立视觉树，RelativeSource/属性继承在其中拿不到宿主控件，
        /// 而资源查找沿逻辑树（Popup → 卡片 → 画布）解析，两种插槽因此共用同一条通道。
        /// </summary>
        public static readonly DependencyProperty NodeExtensionTemplateProperty = DependencyProperty.Register(
            nameof(NodeExtensionTemplate), typeof(DataTemplate), typeof(GraphCanvasView),
            new PropertyMetadata(null, OnNodeExtensionTemplateChanged));

        /// <summary>悬浮卡正文模板（同上，经资源键下送）</summary>
        public static readonly DependencyProperty PopupContentTemplateProperty = DependencyProperty.Register(
            nameof(PopupContentTemplate), typeof(DataTemplate), typeof(GraphCanvasView),
            new PropertyMetadata(null, OnPopupContentTemplateChanged));

        /// <summary>节点右键菜单（页面注入；预览页不注入即无菜单）</summary>
        public static readonly DependencyProperty NodeContextMenuProperty = DependencyProperty.Register(
            nameof(NodeContextMenu), typeof(ContextMenu), typeof(GraphCanvasView), new PropertyMetadata(null));

        /// <summary>连线右键菜单（页面注入）</summary>
        public static readonly DependencyProperty ConnectionContextMenuProperty = DependencyProperty.Register(
            nameof(ConnectionContextMenu), typeof(ContextMenu), typeof(GraphCanvasView), new PropertyMetadata(null));

        /// <summary>画布空白右键菜单（页面注入；挂在控件内的 ScrollViewer 上，空白视口也能弹）</summary>
        public static readonly DependencyProperty CanvasContextMenuProperty = DependencyProperty.Register(
            nameof(CanvasContextMenu), typeof(ContextMenu), typeof(GraphCanvasView), new PropertyMetadata(null));

        /// <summary>
        /// 节点卡是否显示悬浮提示（默认 true，编辑页保持原行为）。
        /// 预览页的节点卡自带悬浮卡，两个浮层会叠在一起互相遮挡，故那里置 false。
        /// </summary>
        public static readonly DependencyProperty ShowNodeToolTipProperty = DependencyProperty.Register(
            nameof(ShowNodeToolTip), typeof(bool), typeof(GraphCanvasView), new PropertyMetadata(true));

        #endregion

        #region 事件

        /// <summary>节点拖动产生新坐标（页面决定是否写回节点）</summary>
        public event EventHandler<GraphCanvasNodeMovedEventArgs>? NodeMoved;

        /// <summary>节点双击（编辑页打开节点编辑大窗）</summary>
        public event EventHandler<object>? NodeActivated;

        /// <summary>节点被 Ctrl/Shift + 点击切换选中（仅 <see cref="MultiSelectToggleEnabled"/> 为 true 时发出）</summary>
        public event EventHandler<object>? NodeSelectionToggled;

        /// <summary>节点拖动开始（编辑页据此开一个撤销步骤）</summary>
        public event EventHandler<object>? NodeDragStarted;

        /// <summary>节点拖动结束（编辑页据此提交撤销步骤）</summary>
        public event EventHandler<object?>? NodeDragCompleted;

        /// <summary>端口拖到目标节点松手：页面负责校验并建连（<see cref="GraphCanvasConnectionEventArgs.ErrorText"/> 回传失败原因）</summary>
        public event EventHandler<GraphCanvasConnectionEventArgs>? ConnectionRequested;

        /// <summary>画布提示消息（建连失败原因等，由页面显示到状态栏）</summary>
        public event EventHandler<string>? StatusMessage;

        /// <summary>拖拽悬停画布（页面设置 <see cref="GraphCanvasDropEventArgs.Effects"/>）</summary>
        public event EventHandler<GraphCanvasDropEventArgs>? CanvasDragOver;

        /// <summary>拖拽落到画布（页面按 <see cref="GraphCanvasDropEventArgs.CanvasPosition"/> 建节点）</summary>
        public event EventHandler<GraphCanvasDropEventArgs>? CanvasDrop;

        #endregion

        #region 字段

        /// <summary>连线拖拽中的源节点（null 表示未在拖拽）</summary>
        private IGraphCanvasNode? _connectionSource;

        /// <summary>是否正在平移画布（空白处左键按住拖动）</summary>
        private bool _isPanning;

        /// <summary>平移按下起点（相对 ScrollViewer 坐标，与滚动偏移同一坐标系）</summary>
        private Point _panStartPoint;

        private double _panStartHorizontalOffset;

        private double _panStartVerticalOffset;

        /// <summary>本次平移是否真的动过（位移 &gt; 4px）：只有「点空白未拖」才取消选中</summary>
        private bool _panMoved;

        /// <summary>扩展槽模板的资源键（卡片模板里用同名键 DynamicResource 取）</summary>
        private const string NodeExtensionTemplateResourceKey = "GraphCanvasNodeExtensionTemplate";

        /// <summary>悬浮卡正文模板的资源键（同上）</summary>
        private const string PopupContentTemplateResourceKey = "GraphCanvasNodePopupContentTemplate";

        /// <summary>
        /// 页面未注入模板时的占位。必须给个「空模板」而不是留 null：ContentPresenter 的
        /// ContentTemplate 为 null 时会退化成 TextBlock 画 Content.ToString()，
        /// 节点卡上就会满屏「AppFramework.ViewModels.Archive.GraphNodeViewModel」。
        /// </summary>
        private static readonly DataTemplate EmptyTemplate = new();

        #endregion

        public GraphCanvasView()
        {
            InitializeComponent();
            Resources[NodeExtensionTemplateResourceKey] = EmptyTemplate;
            Resources[PopupContentTemplateResourceKey] = EmptyTemplate;
        }

        private static void OnNodeExtensionTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is GraphCanvasView view)
            {
                view.Resources[NodeExtensionTemplateResourceKey] = e.NewValue ?? EmptyTemplate;
            }
        }

        private static void OnPopupContentTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is GraphCanvasView view)
            {
                view.Resources[PopupContentTemplateResourceKey] = e.NewValue ?? EmptyTemplate;
            }
        }

        #region 属性

        /// <summary>节点集合</summary>
        public IEnumerable? Nodes
        {
            get => (IEnumerable?)GetValue(NodesProperty);
            set => SetValue(NodesProperty, value);
        }

        /// <summary>连线集合</summary>
        public IEnumerable? Connections
        {
            get => (IEnumerable?)GetValue(ConnectionsProperty);
            set => SetValue(ConnectionsProperty, value);
        }

        /// <summary>画布逻辑宽度</summary>
        public double CanvasWidth
        {
            get => (double)GetValue(CanvasWidthProperty);
            set => SetValue(CanvasWidthProperty, value);
        }

        /// <summary>画布逻辑高度</summary>
        public double CanvasHeight
        {
            get => (double)GetValue(CanvasHeightProperty);
            set => SetValue(CanvasHeightProperty, value);
        }

        /// <summary>缩放倍率</summary>
        public double Zoom
        {
            get => (double)GetValue(ZoomProperty);
            set => SetValue(ZoomProperty, value);
        }

        /// <summary>当前选中节点</summary>
        public object? SelectedNode
        {
            get => GetValue(SelectedNodeProperty);
            set => SetValue(SelectedNodeProperty, value);
        }

        /// <summary>当前选中连线</summary>
        public object? SelectedConnection
        {
            get => GetValue(SelectedConnectionProperty);
            set => SetValue(SelectedConnectionProperty, value);
        }

        /// <summary>布局是否可编辑</summary>
        public bool IsLayoutEditable
        {
            get => (bool)GetValue(IsLayoutEditableProperty);
            set => SetValue(IsLayoutEditableProperty, value);
        }

        /// <summary>是否允许 Ctrl/Shift + 点击切换节点（多选语义由页面临听事件后实现）</summary>
        public bool MultiSelectToggleEnabled
        {
            get => (bool)GetValue(MultiSelectToggleEnabledProperty);
            set => SetValue(MultiSelectToggleEnabledProperty, value);
        }

        /// <summary>标题条右侧扩展槽模板</summary>
        public DataTemplate? NodeExtensionTemplate
        {
            get => (DataTemplate?)GetValue(NodeExtensionTemplateProperty);
            set => SetValue(NodeExtensionTemplateProperty, value);
        }

        /// <summary>悬浮卡正文模板</summary>
        public DataTemplate? PopupContentTemplate
        {
            get => (DataTemplate?)GetValue(PopupContentTemplateProperty);
            set => SetValue(PopupContentTemplateProperty, value);
        }

        /// <summary>节点右键菜单</summary>
        public ContextMenu? NodeContextMenu
        {
            get => (ContextMenu?)GetValue(NodeContextMenuProperty);
            set => SetValue(NodeContextMenuProperty, value);
        }

        /// <summary>连线右键菜单</summary>
        public ContextMenu? ConnectionContextMenu
        {
            get => (ContextMenu?)GetValue(ConnectionContextMenuProperty);
            set => SetValue(ConnectionContextMenuProperty, value);
        }

        /// <summary>画布空白右键菜单</summary>
        public ContextMenu? CanvasContextMenu
        {
            get => (ContextMenu?)GetValue(CanvasContextMenuProperty);
            set => SetValue(CanvasContextMenuProperty, value);
        }

        /// <summary>节点卡是否显示悬浮提示（预览页带悬浮卡时置 false，避免与浮卡叠在一起）</summary>
        public bool ShowNodeToolTip
        {
            get => (bool)GetValue(ShowNodeToolTipProperty);
            set => SetValue(ShowNodeToolTipProperty, value);
        }

        #endregion

        #region 公开操作

        /// <summary>让画布获得键盘焦点（Delete/方向键等快捷键的前提）</summary>
        public void FocusCanvas() => GraphCanvas.Focus();

        /// <summary>
        /// 自适应显示：缩放至全部节点可见并尽量居中（空图复位 100%）。
        /// 显式视口跳转前先收掉选中，避免悬浮卡落在旧位置。
        /// </summary>
        public void FitToView()
        {
            SelectedNode = null;

            IReadOnlyList<IGraphCanvasNode> nodes = EnumerateNodes();
            if (nodes.Count == 0)
            {
                Zoom = 1d;
                CanvasScrollViewer.ScrollToHorizontalOffset(0);
                CanvasScrollViewer.ScrollToVerticalOffset(0);
                return;
            }

            FitBounds(nodes, 40d);
        }

        /// <summary>
        /// 把节点滚到视口中央（撤销/重做、结果反选等场景由页面请求）。
        /// Id 为空或找不到节点时直接返回，不动视口。
        /// </summary>
        public void RevealNode(string? nodeId)
        {
            if (string.IsNullOrEmpty(nodeId))
            {
                return;
            }

            IGraphCanvasNode? node = EnumerateNodes()
                .FirstOrDefault(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));
            if (node is null)
            {
                return;
            }

            double zoom = Zoom;
            double targetX = node.EditorX * zoom + GraphCanvasMetrics.NodeWidth * zoom / 2;
            double targetY = node.EditorY * zoom + GraphCanvasMetrics.NodeHeight * zoom / 2;
            CanvasScrollViewer.UpdateLayout();
            CanvasScrollViewer.ScrollToHorizontalOffset(Math.Max(0, targetX - CanvasScrollViewer.ViewportWidth / 2));
            CanvasScrollViewer.ScrollToVerticalOffset(Math.Max(0, targetY - CanvasScrollViewer.ViewportHeight / 2));
        }

        #endregion

        #region 节点选中与拖动

        /// <summary>
        /// 节点区 Preview 按下：双击抛 <see cref="NodeActivated"/>。
        /// 必须挂在 Preview 上：标题区整条被拖动 Thumb 盖住，Thumb 会先捕获鼠标并置 Handled，
        /// 那时没有任何冒泡处理器能收到标题上的双击。
        /// </summary>
        private void OnNodePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2
                || IsInsideButton(e.OriginalSource as DependencyObject)
                || sender is not FrameworkElement { DataContext: IGraphCanvasNode node })
            {
                return;
            }

            SetSelection(node, null);
            e.Handled = true;
            NodeActivated?.Invoke(this, node);
        }

        /// <summary>节点主体点击：选中该节点（双击已由 Preview 挂点截走）</summary>
        private void OnNodeMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 扩展槽里的按钮/开关自己处理点击，不参与「点卡片=选中」
            if (IsInsideButton(e.OriginalSource as DependencyObject))
            {
                return;
            }

            if (sender is FrameworkElement { DataContext: IGraphCanvasNode node })
            {
                SetSelection(node, null);

                // 叠加选择语义交给页面：预览页据此把节点加入/移出聚焦集合
                bool additive = MultiSelectToggleEnabled
                    && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                if (additive)
                {
                    NodeSelectionToggled?.Invoke(this, node);
                }

                GraphCanvas.Focus();
                e.Handled = true;
            }
        }

        /// <summary>节点标题拖动开始：选中该节点，并把「是否移动」交给页面决定（撤销步骤由页面开）</summary>
        private void OnNodeDragStarted(object sender, DragStartedEventArgs e)
        {
            if (!IsLayoutEditable || sender is not Thumb { DataContext: IGraphCanvasNode node })
            {
                return;
            }

            SetSelection(node, null);
            NodeDragStarted?.Invoke(this, node);
            GraphCanvas.Focus();
            // 拖动中暂时隐退悬浮卡：PlacementTarget 固定后卡片追不上实时位置，会盖住卡自身与连线目标
            node.IsDragging = true;
        }

        /// <summary>节点标题拖动增量：DragDelta 为屏幕像素，须除缩放倍率折算；越界不在这里兜（页面负责扩画布）</summary>
        private void OnNodeDragDelta(object sender, DragDeltaEventArgs e)
        {
            if (!IsLayoutEditable || sender is not Thumb { DataContext: IGraphCanvasNode node })
            {
                return;
            }

            double x = Math.Max(0, Math.Round(node.EditorX + e.HorizontalChange / Zoom));
            double y = Math.Max(0, Math.Round(node.EditorY + e.VerticalChange / Zoom));
            NodeMoved?.Invoke(this, new GraphCanvasNodeMovedEventArgs(node, x, y));
        }

        /// <summary>节点标题拖动结束：复位拖动标志并通知页面提交撤销步骤</summary>
        private void OnNodeDragCompleted(object sender, DragCompletedEventArgs e)
        {
            if (sender is Thumb { DataContext: IGraphCanvasNode node })
            {
                node.IsDragging = false;
                NodeDragCompleted?.Invoke(this, node);
                return;
            }

            NodeDragCompleted?.Invoke(this, null);
        }

        /// <summary>按下点是否落在按钮上（按钮自带单击语义，不走卡片级选中/拖动）</summary>
        private static bool IsInsideButton(DependencyObject? source)
        {
            for (DependencyObject? current = source;
                current is not null;
                current = VisualTreeHelper.GetParent(current))
            {
                if (current is ButtonBase)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>写入选中（双向 DP 会同步到页面 VM）</summary>
        private void SetSelection(object? node, object? connection)
        {
            SelectedNode = node;
            SelectedConnection = connection;
        }

        #endregion

        #region 连线（输出端口拖出 → 目标节点松开）

        /// <summary>输出端口按下：开始连线（画布捕获鼠标 + 临时虚线预览）</summary>
        private void OnOutputPortMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsLayoutEditable || sender is not FrameworkElement { DataContext: IGraphCanvasNode node })
            {
                return;
            }

            _connectionSource = node;
            GraphCanvas.CaptureMouse();
            UpdatePreviewConnection(
                GraphCanvasMetrics.GetOutputPortPoint(node.EditorX, node.EditorY),
                e.GetPosition(GraphCanvas));
            PreviewPath.Visibility = Visibility.Visible;
            e.Handled = true;
        }

        /// <summary>画布鼠标移动（事件源为 ScrollViewer）：平移画布或连线拖拽中更新临时线终点</summary>
        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (_isPanning)
            {
                Point current = e.GetPosition(CanvasScrollViewer);
                // 真动过才算平移：低于阈值的抖动仍按「点空白」处理（松手时才取消选中）
                if (!_panMoved
                    && (Math.Abs(current.X - _panStartPoint.X) > 4 || Math.Abs(current.Y - _panStartPoint.Y) > 4))
                {
                    _panMoved = true;

                    // 平移一开始就收掉选中：悬浮卡是独立 HWND，画布滚动改的是 ScrollViewer 偏移，
                    // 节点布局坐标没变，卡片不会跟着节点走（会“漂”在原地盖住连线）
                    SelectedNode = null;
                }

                CanvasScrollViewer.ScrollToHorizontalOffset(_panStartHorizontalOffset - (current.X - _panStartPoint.X));
                CanvasScrollViewer.ScrollToVerticalOffset(_panStartVerticalOffset - (current.Y - _panStartPoint.Y));
                e.Handled = true;
                return;
            }

            if (_connectionSource is not null)
            {
                UpdatePreviewConnection(
                    GraphCanvasMetrics.GetOutputPortPoint(_connectionSource.EditorX, _connectionSource.EditorY),
                    e.GetPosition(GraphCanvas));
            }
        }

        /// <summary>画布松开：先结束平移（如有），再结束连线（命中目标节点则请求建连）</summary>
        private void OnCanvasMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isPanning)
            {
                _isPanning = false;
                GraphCanvas.ReleaseMouseCapture();
                CanvasScrollViewer.ClearValue(CursorProperty);

                // 未发生位移才算「点空白」：平移本身已在 MouseMove 里收掉选中
                if (!_panMoved)
                {
                    SetSelection(null, null);
                }

                e.Handled = true;
                return;
            }

            if (_connectionSource is null)
            {
                return;
            }

            GraphCanvas.ReleaseMouseCapture();
            PreviewPath.Visibility = Visibility.Collapsed;

            IGraphCanvasNode source = _connectionSource;
            _connectionSource = null;

            IGraphCanvasNode? target = HitTestNode(e.GetPosition(GraphCanvas));
            if (target is not null && !ReferenceEquals(target, source))
            {
                GraphCanvasConnectionEventArgs args = new(source.Id, target.Id);
                ConnectionRequested?.Invoke(this, args);
                if (!string.IsNullOrEmpty(args.ErrorText))
                {
                    StatusMessage?.Invoke(this, args.ErrorText!);
                }
            }

            e.Handled = true;
        }

        /// <summary>
        /// 画布空白按下：非连线拖拽时启动左键平移（手型光标 + 捕获鼠标）。
        /// 事件源是铺满视口的 ScrollViewer（画布内的事件冒泡上来），所以「画布之外的空白视口」也能平移。
        /// 这里不清选中：按下即清会让「点一下空白」先闪一下。
        /// </summary>
        private void OnCanvasMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_connectionSource is null)
            {
                _isPanning = true;
                _panMoved = false;
                _panStartPoint = e.GetPosition(CanvasScrollViewer);
                _panStartHorizontalOffset = CanvasScrollViewer.HorizontalOffset;
                _panStartVerticalOffset = CanvasScrollViewer.VerticalOffset;
                CanvasScrollViewer.Cursor = Cursors.Hand;
                GraphCanvas.CaptureMouse();
            }

            GraphCanvas.Focus();
        }

        /// <summary>鼠标捕获丢失（拖拽中断，如 Alt+Tab）：复位平移状态与手型光标</summary>
        private void OnCanvasLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!_isPanning)
            {
                return;
            }

            _isPanning = false;
            CanvasScrollViewer.ClearValue(CursorProperty);
        }

        /// <summary>更新临时连线（贝塞尔，与正式连线同规则）</summary>
        private void UpdatePreviewConnection(Point start, Point end)
        {
            PreviewPath.Data = GraphCanvasMetrics.BuildConnectionGeometry(start, end);
        }

        /// <summary>画布坐标命中测试：沿视觉树向上找节点（忽略连线与画布背景）</summary>
        private IGraphCanvasNode? HitTestNode(Point position)
        {
            HitTestResult? hit = VisualTreeHelper.HitTest(GraphCanvas, position);
            for (DependencyObject? current = hit?.VisualHit;
                current is not null;
                current = VisualTreeHelper.GetParent(current))
            {
                if (ReferenceEquals(current, GraphCanvas))
                {
                    break;
                }

                if (current is FrameworkElement { DataContext: IGraphCanvasNode node })
                {
                    return node;
                }
            }

            return null;
        }

        /// <summary>连线点击：选中该连线（清掉节点选中，两者互斥）</summary>
        private void OnConnectionMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: IGraphCanvasEdge connection })
            {
                SetSelection(null, connection);
                GraphCanvas.Focus();
                e.Handled = true;
            }
        }

        #endregion

        #region 拖放（工具箱落点建节点，仅编辑页开启）

        private void OnCanvasDragOver(object sender, DragEventArgs e)
        {
            GraphCanvasDropEventArgs args = new(e.Data, e.GetPosition(GraphCanvas))
            {
                Effects = DragDropEffects.None,
            };
            CanvasDragOver?.Invoke(this, args);
            e.Effects = args.Effects;
            e.Handled = true;
        }

        private void OnCanvasDrop(object sender, DragEventArgs e)
        {
            GraphCanvasDropEventArgs args = new(e.Data, e.GetPosition(GraphCanvas))
            {
                Effects = e.Effects,
            };
            CanvasDrop?.Invoke(this, args);
            e.Handled = args.Handled;
        }

        #endregion

        #region 缩放与自适应

        /// <summary>
        /// Ctrl+滚轮缩放画布（以鼠标位置为锚点保持视口内容稳定；普通滚轮不拦截，保留滚动语义）。
        /// 触达缩放边界时实际倍率与 factor 不同，须按实际倍率修正滚动偏移。
        /// </summary>
        private void OnCanvasPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                // 普通滚轮不拦截，交给 ScrollViewer 自己滚；滚动后悬浮卡会脱开节点（Popup 不跟随滚动偏移），
                // 与平移同一规则：滚动就收掉选中。只有「这一滚确实会动」才清。
                bool willScroll = e.Delta > 0
                    ? CanvasScrollViewer.VerticalOffset > 0
                    : CanvasScrollViewer.VerticalOffset < CanvasScrollViewer.ScrollableHeight;
                if (willScroll)
                {
                    SelectedNode = null;
                }

                return;
            }

            double oldZoom = Zoom;
            double factor = e.Delta > 0 ? 1.1 : 1 / 1.1;
            Zoom = Math.Clamp(oldZoom * factor, GraphCanvasMetrics.MinZoom, GraphCanvasMetrics.MaxZoom);
            double actual = oldZoom > 0 ? Zoom / oldZoom : 1.0;

            // 鼠标锚点缩放：锚点下内容保持不动 → offset' = (anchor + offset) * actual - anchor
            Point anchor = e.GetPosition(CanvasScrollViewer);
            CanvasScrollViewer.UpdateLayout();
            CanvasScrollViewer.ScrollToHorizontalOffset(
                Math.Max(0, (anchor.X + CanvasScrollViewer.HorizontalOffset) * actual - anchor.X));
            CanvasScrollViewer.ScrollToVerticalOffset(
                Math.Max(0, (anchor.Y + CanvasScrollViewer.VerticalOffset) * actual - anchor.Y));
            e.Handled = true;
        }

        /// <summary>把给定节点的包围盒（含 padding）缩放并居中到视口</summary>
        private void FitBounds(IReadOnlyList<IGraphCanvasNode> nodes, double padding)
        {
            double minX = nodes.Min(n => n.EditorX) - padding;
            double minY = nodes.Min(n => n.EditorY) - padding;
            double maxX = nodes.Max(n => n.EditorX + GraphCanvasMetrics.NodeWidth) + padding;
            double maxY = nodes.Max(n => n.EditorY + GraphCanvasMetrics.NodeHeight) + padding;
            double bboxWidth = maxX - minX;
            double bboxHeight = maxY - minY;

            double viewportWidth = CanvasScrollViewer.ViewportWidth;
            double viewportHeight = CanvasScrollViewer.ViewportHeight;
            double zoom = Math.Clamp(
                Math.Min(Math.Min(viewportWidth / bboxWidth, viewportHeight / bboxHeight), 1.0),
                GraphCanvasMetrics.MinZoom,
                GraphCanvasMetrics.MaxZoom);
            Zoom = Math.Round(zoom * 20) / 20;   // 步进 5% 取整，避免非整倍率

            // 内容居中：偏移 = 内容超出视口部分的一半 + 内容起点（内容小于视口时贴起点）
            CanvasScrollViewer.UpdateLayout();
            CanvasScrollViewer.ScrollToHorizontalOffset(
                Math.Max(0, (bboxWidth * Zoom - viewportWidth) / 2 + minX * Zoom));
            CanvasScrollViewer.ScrollToVerticalOffset(
                Math.Max(0, (bboxHeight * Zoom - viewportHeight) / 2 + minY * Zoom));
        }

        private static object CoerceZoom(DependencyObject d, object baseValue)
        {
            double value = (double)baseValue;
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return 1d;
            }

            return Math.Clamp(value, GraphCanvasMetrics.MinZoom, GraphCanvasMetrics.MaxZoom);
        }

        #endregion

        #region 内部工具

        /// <summary>当前节点集合（只取实现了画布节点契约的元素）</summary>
        private IReadOnlyList<IGraphCanvasNode> EnumerateNodes()
        {
            return Nodes is null ? [] : [.. Nodes.OfType<IGraphCanvasNode>()];
        }

        private static void OnNodesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            // 节点集合换代（撤销/重载）时画布不需要额外动作：容器位置由绑定跟随，
            // 这里只把残留的拖动/连线中间态清掉，避免指向已废弃节点。
            if (d is GraphCanvasView view)
            {
                view._connectionSource = null;
                view.PreviewPath.Visibility = Visibility.Collapsed;
            }
        }

        #endregion
    }

    /// <summary>节点拖动产生新坐标（页面据此写回节点并扩展画布）。</summary>
    public sealed class GraphCanvasNodeMovedEventArgs : EventArgs
    {
        public GraphCanvasNodeMovedEventArgs(IGraphCanvasNode node, double x, double y)
        {
            Node = node;
            X = x;
            Y = y;
        }

        /// <summary>被拖动的节点</summary>
        public IGraphCanvasNode Node { get; }

        /// <summary>目标逻辑坐标 X</summary>
        public double X { get; }

        /// <summary>目标逻辑坐标 Y</summary>
        public double Y { get; }
    }

    /// <summary>端口拖到目标节点松手时的建连请求（页面校验后回填失败原因）。</summary>
    public sealed class GraphCanvasConnectionEventArgs : EventArgs
    {
        public GraphCanvasConnectionEventArgs(string fromNodeId, string toNodeId)
        {
            FromNodeId = fromNodeId;
            ToNodeId = toNodeId;
        }

        /// <summary>源节点 Id</summary>
        public string FromNodeId { get; }

        /// <summary>目标节点 Id</summary>
        public string ToNodeId { get; }

        /// <summary>建连失败原因（空=成功；由页面回填，画布转成状态栏提示）</summary>
        public string? ErrorText { get; set; }
    }

    /// <summary>画布拖放事件参数（页面按落点建节点）。</summary>
    public sealed class GraphCanvasDropEventArgs : EventArgs
    {
        public GraphCanvasDropEventArgs(IDataObject data, Point canvasPosition)
        {
            Data = data;
            CanvasPosition = canvasPosition;
        }

        /// <summary>拖拽载荷</summary>
        public IDataObject Data { get; }

        /// <summary>落点（画布逻辑坐标，已含缩放逆变换）</summary>
        public Point CanvasPosition { get; }

        /// <summary>拖放效果（悬停阶段由页面设定）</summary>
        public DragDropEffects Effects { get; set; }

        /// <summary>是否已处理（落点建节点成功后置 true）</summary>
        public bool Handled { get; set; }
    }
}
