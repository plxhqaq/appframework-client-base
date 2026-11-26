using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 重排请求的阶段。一次拖拽的请求序列恒为「若干 <see cref="Moving"/> + 一条收尾标记」，
    /// 接收方据此把整段拖动收敛成一步历史（拖动中的每条 Moving 不必各自入栈）。
    /// </summary>
    public enum SortableListReorderPhase
    {
        /// <summary>拖动过程中的一次实时重排（每跨过一行发一条）</summary>
        Moving,

        /// <summary>拖动正常结束：当前顺序即为最终结果，接收方到此把本次拖动入栈并关闭会话</summary>
        Completed,

        /// <summary>拖动被取消（Esc）：项已移回起始位，接收方应作废本次会话、不留历史</summary>
        Cancelled
    }

    /// <summary>
    /// 列表重排请求：把 <see cref="OldIndex"/> 处的项移到 <see cref="NewIndex"/>。
    /// 两个下标都是「本次重排之前」列表里的位置，语义与 List&lt;T&gt; 的「先移除、再按 NewIndex 插入」一致。
    /// </summary>
    public sealed class SortableListReorderRequest
    {
        /// <summary>被拖动的数据项（不是行容器：容器在每次重排后都会重建）</summary>
        public object? Item { get; init; }

        /// <summary>拖动前所在下标</summary>
        public int OldIndex { get; init; }

        /// <summary>落位目标下标</summary>
        public int NewIndex { get; init; }

        /// <summary>本次请求的阶段（默认按实时重排处理）</summary>
        public SortableListReorderPhase Phase { get; init; } = SortableListReorderPhase.Moving;
    }

    /// <summary>
    /// 列表拖拽排序附加行为：挂到任意 ItemsControl 上，按住行容器拖动即可实时改变顺序。
    /// </summary>
    /// <remarks>
    /// 用法：
    /// <code>
    /// &lt;ListBox controls:SortableListBehavior.IsEnabled="True"
    ///          controls:SortableListBehavior.ReorderCommand="{Binding MoveItemCommand}" /&gt;
    /// </code>
    ///
    /// 契约（为什么行为从不自己改 ItemsSource）：本行为唯一的出口是执行 ReorderCommand，
    /// 参数是 <see cref="SortableListReorderRequest"/>。已排序/只读的 ICollectionView
    /// （ListCollectionView 带 Filter + SortDescription）在视图上根本不允许 Move，排序语义只能留在
    /// ViewModel；行为一旦直接改集合，就把「重编号 + 入栈撤回 + 结构推送」这些业务写进了视图层。
    ///
    /// 为什么不用 DragDrop.DoDragDrop：它会阻塞消息循环、拖影只能由系统光标画，结构上做不出
    /// 「原位留空 + 邻居挤开 + 插入反馈」。这里改用鼠标捕获 + 实时重排：
    ///   · 拖影：进入拖拽态先对行容器抓一张快照放进 Adorner；取不到装饰层时只降级拖影，排序照常；
    ///   · 原位留空：被拖行 Visibility=Hidden（保留槽位），这个空槽就是可移动的落位缺口；
    ///   · 挤开：重排后对新旧下标之间的行先给 ±槽高 的位移、再补间回 0，视觉上就是两侧让位。
    ///
    /// 一步撤销的口径：拖动中的重排是实时的，收尾时再补一条结束标记（正常松手 Completed、
    /// Esc 取消 Cancelled）。接收方在首条 Moving 时拍「拖动前」快照，收尾时才决定入栈还是作废，
    /// 一次拖拽因此只产生一步历史，见 <see cref="SortableListReorderPhase"/>。
    ///
    /// 容器会重建（集合视图 Refresh 是 Reset，行容器重新生成），所以跟踪的是数据项：
    /// 每次重排后都按 ContainerFromItem(拖拽项) 重新解析容器，并在 ContainersGenerated 时
    /// 再补一次「重新隐藏 + 补间」（用单个 Dispatcher 回调合并，避免一次布局里重入多次）。
    /// </remarks>
    public static class SortableListBehavior
    {
        /// <summary>指针进入列表可视区上下多少像素内开始自动滚动</summary>
        private const double AutoScrollEdge = 24;

        /// <summary>每次自动滚动的步长（像素）</summary>
        private const double AutoScrollStep = 32;

        /// <summary>是否启用拖拽排序</summary>
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(SortableListBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

        /// <summary>重排命令（参数为 <see cref="SortableListReorderRequest"/>）；不挂则只显示拖影、不改变顺序</summary>
        public static readonly DependencyProperty ReorderCommandProperty = DependencyProperty.RegisterAttached(
            "ReorderCommand", typeof(ICommand), typeof(SortableListBehavior),
            new PropertyMetadata(null));

        /// <summary>拖影不透明度（默认 0.85）</summary>
        public static readonly DependencyProperty GhostOpacityProperty = DependencyProperty.RegisterAttached(
            "GhostOpacity", typeof(double), typeof(SortableListBehavior),
            new PropertyMetadata(0.85));

        /// <summary>
        /// 邻居补间时长；默认 <see cref="Duration.Automatic"/> 表示跟随 MotionManager.LocalDuration
        /// （动画总闸关闭时为零长，直接落终态）。
        /// </summary>
        public static readonly DependencyProperty ShiftDurationProperty = DependencyProperty.RegisterAttached(
            "ShiftDuration", typeof(Duration), typeof(SortableListBehavior),
            new PropertyMetadata(Duration.Automatic));

        /// <summary>拖拽会话状态：挂在控件上，一次按下到松开之间有效</summary>
        private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
            "State", typeof(DragState), typeof(SortableListBehavior), new PropertyMetadata(null));

        public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

        public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

        public static void SetReorderCommand(DependencyObject element, ICommand value) => element.SetValue(ReorderCommandProperty, value);

        public static ICommand? GetReorderCommand(DependencyObject element) => (ICommand?)element.GetValue(ReorderCommandProperty);

        public static void SetGhostOpacity(DependencyObject element, double value) => element.SetValue(GhostOpacityProperty, value);

        public static double GetGhostOpacity(DependencyObject element) => (double)element.GetValue(GhostOpacityProperty);

        public static void SetShiftDuration(DependencyObject element, Duration value) => element.SetValue(ShiftDurationProperty, value);

        public static Duration GetShiftDuration(DependencyObject element) => (Duration)element.GetValue(ShiftDurationProperty);

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ItemsControl owner) { return; }

            Detach(owner);
            if (e.NewValue is true) { Attach(owner); }
        }

        private static void Attach(ItemsControl owner)
        {
            DragState state = new(owner);
            owner.SetValue(StateProperty, state);

            owner.PreviewMouseLeftButtonDown += state.OnPreviewMouseLeftButtonDown;
            owner.PreviewMouseMove += state.OnPreviewMouseMove;
            // 松开与丢捕获允许已处理：行内的按钮/勾选/下拉会先把这两个事件标记已处理，
            // 不挂 handledEventsToo 就收不到，会话会停在「按下未拖」的脏状态里
            owner.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler(state.OnMouseLeftButtonUp), true);
            owner.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(state.OnLostMouseCapture), true);
            owner.Unloaded += state.OnUnloaded;
            owner.IsVisibleChanged += state.OnIsVisibleChanged;
            owner.ItemContainerGenerator.StatusChanged += state.OnGeneratorStatusChanged;
        }

        private static void Detach(ItemsControl owner)
        {
            if (owner.GetValue(StateProperty) is not DragState state) { return; }

            state.Finish();

            owner.PreviewMouseLeftButtonDown -= state.OnPreviewMouseLeftButtonDown;
            owner.PreviewMouseMove -= state.OnPreviewMouseMove;
            owner.RemoveHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler(state.OnMouseLeftButtonUp));
            owner.RemoveHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(state.OnLostMouseCapture));
            owner.Unloaded -= state.OnUnloaded;
            owner.IsVisibleChanged -= state.OnIsVisibleChanged;
            owner.ItemContainerGenerator.StatusChanged -= state.OnGeneratorStatusChanged;

            owner.ClearValue(StateProperty);
        }

        private enum DragPhase
        {
            /// <summary>未按下</summary>
            Idle,

            /// <summary>已按下但还没超过拖拽阈值（此时不能抢捕获，否则行内控件点不动）</summary>
            Pressed,

            /// <summary>拖拽中</summary>
            Dragging
        }

        /// <summary>一次拖拽会话的全部状态（在 Enable 期间唯一存在）</summary>
        private sealed class DragState
        {
            private readonly Dictionary<FrameworkElement, ShiftInfo> _shifts = [];

            /// <summary>会话期间挂了兜底钩子的宿主窗口（Esc / 列表外松手 / 失活都要能收尾）</summary>
            private Window? _sessionHost;

            /// <summary>拖影位图：整个会话期间保留，装饰层重建导致拖影丢了时可以重挂</summary>
            private Image? _snapshot;

            private bool _syncQueued;

            public DragState(ItemsControl owner)
            {
                Owner = owner;
            }

            public ItemsControl Owner { get; }

            public DragPhase Phase { get; set; }

            /// <summary>被拖动的数据项（容器会重建，只有它稳定）</summary>
            public object? Item { get; set; }

            /// <summary>当前被拖行容器</summary>
            public FrameworkElement? Container { get; set; }

            public Point PressPoint { get; set; }

            /// <summary>抓取点在行容器内的偏移（容器坐标，重建后仍然有效）</summary>
            public Vector GrabOffset { get; set; }

            /// <summary>拖动前的下标（Esc 取消时回位用）</summary>
            public int OriginIndex { get; set; }

            public double SlotHeight { get; set; }

            public bool ShiftPending { get; set; }

            public int ShiftFrom { get; set; }

            public int ShiftTo { get; set; }

            public DragGhostAdorner? Ghost { get; set; }

            public AdornerLayer? GhostLayer { get; set; }

            public Cursor? RestoreCursor { get; set; }

            /// <summary>收尾中：用来过滤自己释放捕获所触发的 LostMouseCapture</summary>
            public bool Finishing { get; set; }

            /// <summary>本次拖拽是否真的挪动过位置（决定收尾要不要补发 Completed）</summary>
            public bool HasMoved { get; set; }

            // ==================== 起点判定 ====================

            public void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
            {
                if (Phase != DragPhase.Idle || Finishing) { return; }
                if (e.ChangedButton != MouseButton.Left || !Owner.IsVisible) { return; }
                if (e.OriginalSource is not DependencyObject source) { return; }

                FrameworkElement? container = FindContainer(Owner, source);
                if (container is null) { return; }

                // 落在行内交互控件上（单选/勾选/开关/色板下拉/滚动条）不启动拖拽：那些控件自己要用这个按下
                if (IsInteractiveSource(source, container)) { return; }

                object? item = Owner.ItemContainerGenerator.ItemFromContainer(container);
                if (item is null || ReferenceEquals(item, DependencyProperty.UnsetValue)) { return; }

                int index = Owner.ItemContainerGenerator.IndexFromContainer(container);
                if (index < 0) { return; }

                Item = item;
                Container = container;
                OriginIndex = index;
                PressPoint = e.GetPosition(Owner);
                GrabOffset = (Vector)e.GetPosition(container);
                Phase = DragPhase.Pressed;
            }

            // ==================== 拖动 ====================

            public void OnPreviewMouseMove(object sender, MouseEventArgs e)
            {
                if (Phase == DragPhase.Idle || Finishing) { return; }

                // 行内按钮会把 MouseLeftButtonUp 标记已处理，靠这里兜住「按下未拖就松开」的脏状态
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    Finish();
                    return;
                }

                Point pointer = e.GetPosition(Owner);

                if (Phase == DragPhase.Pressed)
                {
                    Vector moved = pointer - PressPoint;
                    if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
                        && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
                    {
                        return;
                    }

                    if (!BeginDrag(pointer))
                    {
                        Finish();
                        return;
                    }
                }

                UpdateDrag(pointer);
                e.Handled = true;
            }

            /// <summary>超过拖拽阈值：抓快照、抢捕获、原位留空、进入拖拽态</summary>
            private bool BeginDrag(Point pointer)
            {
                FrameworkElement? container = Container;
                if (container is null || !container.IsVisible)
                {
                    container = Owner.ItemContainerGenerator.ContainerFromItem(Item) as FrameworkElement;
                }

                if (container is null) { return false; }

                double slot = container.ActualHeight;
                if (slot <= 0) { return false; }

                SlotHeight = slot;
                Container = container;
                HasMoved = false;

                CreateGhost(container);

                // 捕获用 Element 而非 SubTree：原位留空后隐藏行里的子控件不该再收到鼠标消息
                Mouse.Capture(Owner, CaptureMode.Element);

                container.Visibility = Visibility.Hidden;
                Phase = DragPhase.Dragging;

                RestoreCursor = Owner.Cursor;
                Owner.Cursor = Cursors.SizeAll;

                // 会话期间在窗口层兜底：Esc 取消、鼠标在列表外松开、窗口失活都必须能收尾 ——
                // 这些事件列表自身收不到，漏掉一次就会留下「拖影没撤、原位留空」的脏状态
                _sessionHost = Window.GetWindow(Owner);
                if (_sessionHost is not null)
                {
                    _sessionHost.PreviewKeyDown += OnHostPreviewKeyDown;
                    _sessionHost.AddHandler(
                        UIElement.PreviewMouseLeftButtonUpEvent,
                        new MouseButtonEventHandler(OnHostPreviewMouseLeftButtonUp),
                        handledEventsToo: true);
                    _sessionHost.Deactivated += OnHostDeactivated;
                }

                UpdateGhost(pointer);
                return true;
            }

            private void UpdateDrag(Point pointer)
            {
                // 容器重建（集合视图 Reset）后要重新挂「原位留空」：这里每次都兜一道，
                // ContainersGenerated 只补在没有鼠标移动的间隙
                if (Owner.ItemContainerGenerator.ContainerFromItem(Item) is FrameworkElement container)
                {
                    Container = container;
                    if (container.Visibility != Visibility.Hidden) { container.Visibility = Visibility.Hidden; }
                }

                UpdateGhost(pointer);
                AutoScroll(pointer);

                int target = FindTargetIndex(pointer);
                if (target < 0) { return; }

                int current = CurrentIndex();
                if (current < 0 || current == target) { return; }

                RequestReorder(current, target, animate: true);
            }

            /// <summary>
            /// 指针落在哪一行：首个「布局中线在指针之下」的行，全都不中就是末位。
            /// 换位判定带一圈迟滞（见 <see cref="SettleTarget"/>），位置不抖才对准。
            /// </summary>
            private int FindTargetIndex(Point pointer)
            {
                int count = Owner.Items.Count;
                if (count == 0) { return -1; }

                for (int index = 0; index < count; index++)
                {
                    if (Owner.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container) { continue; }
                    if (!TryGetLayoutBounds(container, out double top, out double height)) { continue; }

                    if (pointer.Y < top + (height / 2)) { return SettleTarget(index, pointer.Y); }
                }

                return SettleTarget(count - 1, pointer.Y);
            }

            /// <summary>
            /// 迟滞：已经停在某个槽位上时，指针要越过该槽中线一段余量才换位。
            /// 否则行高较小时指针的几像素抖动就会触发一次重排（每次重排 = 集合视图 Reset + 重建行容器 + 重排布局），
            /// 表现就是拖动发卡、而且很难把项稳在「某两项之间」。
            /// </summary>
            private int SettleTarget(int raw, double pointerY)
            {
                int current = CurrentIndex();
                if (current < 0 || raw == current) { return raw; }
                if (Owner.ItemContainerGenerator.ContainerFromIndex(current) is not FrameworkElement container) { return raw; }
                if (!TryGetLayoutBounds(container, out double top, out double height)) { return raw; }

                double margin = SwapMargin(height);
                double middle = top + (height / 2);
                bool stillInside = raw > current
                    ? pointerY < middle + margin
                    : pointerY > middle - margin;

                return stillInside ? current : raw;
            }

            /// <summary>换位迟滞距离：槽高的 20%，限制在 4~12px（行高很小的列表也不至于完全粘住）</summary>
            private static double SwapMargin(double slotHeight) => Math.Clamp(slotHeight * 0.2, 4, 12);

            /// <summary>
            /// 行的布局位置（Owner 坐标）。必须走布局槽而不是 TranslatePoint：让位补间期间行被
            /// RenderTransform 平移了最多一整格，按平移后的位置命中会让目标下标在动画里反复跳。
            /// </summary>
            private bool TryGetLayoutBounds(FrameworkElement container, out double top, out double height)
            {
                top = 0;
                height = container.ActualHeight;
                if (height <= 0) { return false; }

                Rect slot = LayoutInformation.GetLayoutSlot(container);
                top = VisualTreeHelper.GetParent(container) is UIElement parent
                    ? parent.TranslatePoint(new Point(slot.X, slot.Y), Owner).Y
                    : slot.Y;

                return true;
            }

            private int CurrentIndex()
            {
                object? item = Item;
                return item is null ? -1 : Owner.Items.IndexOf(item);
            }

            // ==================== 重排与补间 ====================

            private void RequestReorder(int from, int to, bool animate)
            {
                object? item = Item;
                if (item is null) { return; }

                ShiftFrom = from;
                ShiftTo = to;
                ShiftPending = animate;

                if (!ExecuteReorder(Owner, item, from, to, SortableListReorderPhase.Moving))
                {
                    ShiftPending = false;
                    return;
                }

                HasMoved = true;

                // 同步落版：集合视图 Reset 后行容器是延迟生成的，先强制一次布局，
                // 才能在这一帧里重新拿到容器挂 Hidden 并起步补间（否则会闪出一帧重复行）
                Owner.UpdateLayout();
                SyncAfterReorder();
            }

            /// <summary>
            /// 重排之后的统一善后：按数据项重新解析容器、重新挂 Hidden、跑本次补间。
            /// 重排与容器重建都可能触发它，靠 <see cref="ShiftPending"/> 保证补间只播一次。
            /// </summary>
            public void SyncAfterReorder()
            {
                if (Phase != DragPhase.Dragging || Finishing) { return; }

                if (Owner.ItemContainerGenerator.ContainerFromItem(Item) is FrameworkElement container)
                {
                    Container = container;
                    if (container.ActualHeight > 0) { SlotHeight = container.ActualHeight; }
                    if (container.Visibility != Visibility.Hidden) { container.Visibility = Visibility.Hidden; }
                }

                if (!ShiftPending) { return; }

                ShiftPending = false;
                PlayShift();
            }

            /// <summary>
            /// 让位补间：布局已经瞬间跳到新位置，落在新旧下标之间的行先给一个 ±槽高 的位移，
            /// 再补间回 0 —— 视觉上就是两侧被挤开让出一格。
            /// </summary>
            private void PlayShift()
            {
                TimeSpan span = ResolveShiftSpan(Owner);
                double offset = ShiftTo > ShiftFrom ? SlotHeight : -SlotHeight;
                int lower = Math.Min(ShiftFrom, ShiftTo);
                int upper = Math.Max(ShiftFrom, ShiftTo);

                for (int index = lower; index <= upper; index++)
                {
                    // 目标下标上停的就是被拖行本身（恒为 Hidden），不需要补间
                    if (index == ShiftTo) { continue; }
                    if (Owner.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container) { continue; }

                    TranslateTransform shift = EnsureShift(container);
                    shift.BeginAnimation(TranslateTransform.YProperty, null);

                    if (span <= TimeSpan.Zero)
                    {
                        // 动画总闸关闭：布局跳变就是终态，不留位移
                        shift.Y = 0;
                        continue;
                    }

                    shift.Y = offset;

                    DoubleAnimation animation = new(offset, 0, new Duration(span))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    animation.Completed += (_, _) =>
                    {
                        shift.BeginAnimation(TranslateTransform.YProperty, null);
                        shift.Y = 0;
                    };
                    shift.BeginAnimation(TranslateTransform.YProperty, animation);
                }
            }

            /// <summary>取（或补）行容器的位移变换；原本挂着别的变换时记下来，收尾原样还回去</summary>
            private TranslateTransform EnsureShift(FrameworkElement container)
            {
                if (_shifts.TryGetValue(container, out ShiftInfo? existed) && existed is not null) { return existed.Transform; }

                ShiftInfo info;
                if (container.RenderTransform is TranslateTransform reused)
                {
                    info = new ShiftInfo(reused, original: null, created: false);
                }
                else
                {
                    TranslateTransform created = new();
                    info = new ShiftInfo(created, container.RenderTransform, created: true);
                    container.RenderTransform = created;
                }

                _shifts[container] = info;
                return info.Transform;
            }

            private void ClearShifts()
            {
                foreach (KeyValuePair<FrameworkElement, ShiftInfo> pair in _shifts)
                {
                    TranslateTransform shift = pair.Value.Transform;
                    shift.BeginAnimation(TranslateTransform.YProperty, null);
                    shift.Y = 0;
                    if (pair.Value.Created) { pair.Key.RenderTransform = pair.Value.Original; }
                }

                _shifts.Clear();
            }

            // ==================== 拖影 ====================

            private void CreateGhost(FrameworkElement container)
            {
                // 上一次会话的拖影若还在装饰层上，先撤掉：叠着两层的错觉就是「拖影不消失」
                RemoveGhost();

                // 快照必须在隐藏之前抓：Hidden 的元素在 VisualBrush 里取不到内容
                _snapshot = CreateSnapshot(container);
                if (_snapshot is null) { return; }

                double opacity = GetGhostOpacity(Owner);
                _snapshot.Opacity = double.IsNaN(opacity) ? 1 : Math.Clamp(opacity, 0, 1);

                AttachGhost();
            }

            /// <summary>
            /// 把已抓好的快照挂到装饰层。与「抓快照」分开是为了能重挂：拖动途中装饰层被重建
            /// 或拖影被外部移除时，只靠 BeginDrag 那一次挂载会让整段拖拽都没有虚影。
            /// </summary>
            private void AttachGhost()
            {
                if (_snapshot is null || Ghost is not null || Finishing) { return; }

                AdornerLayer? layer = AdornerLayer.GetAdornerLayer(Owner);
                if (layer is null)
                {
                    // 没有装饰层（设计期 / 特殊宿主）：跳过拖影，排序功能照常，降级不降功能
                    return;
                }

                DragGhostAdorner ghost = new(Owner, _snapshot);
                layer.Add(ghost);
                Ghost = ghost;
                GhostLayer = layer;
            }

            private void UpdateGhost(Point pointer)
            {
                // 自愈：拖动中拖影丢了（装饰层重建、被外部撤掉）就按已有快照重挂，位置由 MoveTo 立刻补上
                if (Phase == DragPhase.Dragging) { AttachGhost(); }

                Ghost?.MoveTo(new Point(pointer.X - GrabOffset.X, pointer.Y - GrabOffset.Y));
            }

            private void RemoveGhost()
            {
                DragGhostAdorner? ghost = Ghost;
                AdornerLayer? layer = GhostLayer;

                Ghost = null;
                GhostLayer = null;

                if (ghost is null) { return; }

                // 按装饰层的实际内容判定后再撤（重复撤会抛）：记录的层引用可能已失效（面板重开、元素换层），
                // 这时再按 AdornedElement 反查一次当前层
                if (layer is not null && layer.GetAdorners(Owner)?.Contains(ghost) == true)
                {
                    layer.Remove(ghost);
                    ghost.Release();
                    return;
                }

                AdornerLayer? live = AdornerLayer.GetAdornerLayer(Owner);
                if (live is not null && live.GetAdorners(Owner)?.Contains(ghost) == true)
                {
                    live.Remove(ghost);
                    ghost.Release();
                }
            }

            // ==================== 边缘自动滚动 ====================

            private void AutoScroll(Point pointer)
            {
                ScrollViewer? viewer = FindAncestorScrollViewer(Owner);
                if (viewer is null || viewer.ScrollableHeight <= 0) { return; }

                Point inViewer = Owner.TranslatePoint(pointer, viewer);
                double delta;
                if (inViewer.Y < AutoScrollEdge)
                {
                    delta = -AutoScrollStep;
                }
                else if (inViewer.Y > viewer.ViewportHeight - AutoScrollEdge)
                {
                    delta = AutoScrollStep;
                }
                else
                {
                    return;
                }

                double target = Math.Clamp(viewer.VerticalOffset + delta, 0, viewer.ScrollableHeight);
                if (Math.Abs(target - viewer.VerticalOffset) < 0.5) { return; }

                viewer.ScrollToVerticalOffset(target);
            }

            // ==================== 收尾 ====================

            public void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            {
                if (Phase != DragPhase.Dragging) { return; }

                e.Handled = true;
                Finish();
            }

            public void OnLostMouseCapture(object sender, MouseEventArgs e)
            {
                if (Finishing) { return; }

                // 行内子控件（ListBoxItem、按钮）进出捕获时冒泡到这里的 LostMouseCapture，
                // 丢的不是「我们的」捕获：控件本身还是捕获元素就说明会话没断，
                // 此时收尾会把拖影撤掉、把 Item 置空，拖拽后半程就成了隐藏不回来的空槽
                if (ReferenceEquals(Mouse.Captured, Owner)) { return; }

                Finish();
            }

            /// <summary>
            /// 窗口层的鼠标松开兜底：在列表外（甚至窗口外）松手时列表收不到 MouseLeftButtonUp，
            /// 会话就会停在「拖影没撤、原位留空」。这里统一收尾；只收尾、不标记已处理，正常链路照旧。
            /// </summary>
            public void OnHostPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            {
                if (Phase != DragPhase.Dragging || Finishing) { return; }

                Finish();
            }

            /// <summary>窗口失活（Alt+Tab、弹窗抢焦点）后再也收不到抬起事件，直接收尾</summary>
            public void OnHostDeactivated(object? sender, EventArgs e) => Finish();

            public void OnHostPreviewKeyDown(object sender, KeyEventArgs e)
            {
                if (Phase != DragPhase.Dragging || e.Key != Key.Escape) { return; }

                e.Handled = true;

                object? item = Item;
                bool moved = HasMoved;
                int current = CurrentIndex();
                int origin = OriginIndex;

                // 取消不发 Completed：本次拖动的历史要整段作废
                Finish(notifyCompleted: false);

                // 把项移回起始下标，不播补间（用户按 Esc 就是要马上回到原位），并补发 Cancelled
                // 让接收方作废会话；已回到原下标时 OldIndex == NewIndex，仅关闭会话
                if (moved && item is not null && current >= 0 && origin >= 0)
                {
                    ExecuteReorder(Owner, item, current, origin, SortableListReorderPhase.Cancelled);
                }
            }

            public void OnGeneratorStatusChanged(object? sender, EventArgs e)
            {
                if (Phase != DragPhase.Dragging || Finishing) { return; }
                if (Owner.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated) { return; }
                if (_syncQueued) { return; }

                _syncQueued = true;
                Owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    _syncQueued = false;
                    SyncAfterReorder();
                }));
            }

            public void OnUnloaded(object sender, RoutedEventArgs e) => Finish();

            public void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            {
                // 宿主面板被收起（OverlayTransitionHost 关合走 Visibility）时不能留着拖影与捕获
                if (e.NewValue is false) { Finish(); }
            }

            /// <summary>收尾：撤拖影、还原可见性与变换、放捕获、还原光标。可重入调用（用 Finishing 过滤）</summary>
            public void Finish() => Finish(notifyCompleted: true);

            /// <summary>
            /// 收尾实现。<paramref name="notifyCompleted"/> 为真且本次确实挪动过位置时，补发一条
            /// <see cref="SortableListReorderPhase.Completed"/>：拖动中的重排是实时的，接收方要靠这条
            /// 结束标记把整段拖动收敛成一步。Esc 取消走 false，改由取消路径补发 Cancelled。
            /// </summary>
            private void Finish(bool notifyCompleted)
            {
                if (Finishing) { return; }

                Finishing = true;
                try
                {
                    object? item = Item;
                    int restIndex = notifyCompleted && Phase == DragPhase.Dragging && HasMoved && item is not null
                        ? CurrentIndex()
                        : -1;

                    DetachHostHooks();

                    Phase = DragPhase.Idle;
                    HasMoved = false;
                    ShiftPending = false;

                    RestoreContainer();
                    ClearShifts();
                    RemoveGhost();
                    _snapshot = null;

                    Owner.Cursor = RestoreCursor;
                    RestoreCursor = null;

                    // 自己释放捕获会再触发一次 LostMouseCapture，由 Finishing 挡掉
                    if (Mouse.Captured == Owner) { Mouse.Capture(null); }

                    // 结束标记放在还原之后：列表此时已回到干净布局，接收方按最终顺序落一步历史
                    if (item is not null && restIndex >= 0)
                    {
                        ExecuteReorder(Owner, item, restIndex, restIndex, SortableListReorderPhase.Completed);
                    }
                }
                finally
                {
                    Finishing = false;
                }
            }

            /// <summary>摘掉会话期间挂到宿主窗口上的兜底钩子</summary>
            private void DetachHostHooks()
            {
                if (_sessionHost is null) { return; }

                _sessionHost.PreviewKeyDown -= OnHostPreviewKeyDown;
                _sessionHost.RemoveHandler(
                    UIElement.PreviewMouseLeftButtonUpEvent,
                    new MouseButtonEventHandler(OnHostPreviewMouseLeftButtonUp));
                _sessionHost.Deactivated -= OnHostDeactivated;
                _sessionHost = null;
            }

            /// <summary>
            /// 还原行容器的可见性。只认「当前存活的行容器」而不只信缓存的引用：重排后集合视图
            /// Reset 会重建容器，旧引用失效时列表里会留下一个永久空槽（看到的就是「原位回不来」）。
            /// </summary>
            private void RestoreContainer()
            {
                for (int index = 0; index < Owner.Items.Count; index++)
                {
                    if (Owner.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container
                        && container.Visibility == Visibility.Hidden)
                    {
                        container.Visibility = Visibility.Visible;
                    }
                }

                Container = null;
                Item = null;
            }
        }

        /// <summary>行容器的位移变换与其原状（收尾要原样还回去）</summary>
        private sealed class ShiftInfo
        {
            public ShiftInfo(TranslateTransform transform, Transform? original, bool created)
            {
                Transform = transform;
                Original = original;
                Created = created;
            }

            public TranslateTransform Transform { get; }

            public Transform? Original { get; }

            /// <summary>变换是本行为补上的（原容器没挂 TranslateTransform），收尾要摘掉</summary>
            public bool Created { get; }
        }

        /// <summary>
        /// 拖影层：把行容器快照按「指针 - 抓取点偏移」画在被装饰元素（列表）上方。
        /// 只画不参与命中测试，列表自身的命中/滚动不受影响。
        /// </summary>
        private sealed class DragGhostAdorner : Adorner
        {
            private readonly Image _ghost;
            private readonly TranslateTransform _offset;

            /// <summary>拖影尺寸（行容器的 DIP 尺寸，构造时定死，不再跟着可用空间变）</summary>
            private readonly Size _size;

            /// <summary>已摘掉子视觉：同一个 Visual 不能同时挂在两个 Adorner 下，重挂前必须先释放</summary>
            private bool _released;

            public DragGhostAdorner(UIElement adornedElement, Image ghost)
                : base(adornedElement)
            {
                IsHitTestVisible = false;

                _ghost = ghost;
                _ghost.IsHitTestVisible = false;

                // 尺寸取快照的显式宽高：Adorner 的可用空间是被装饰元素的矩形，
                // 把 constraint 透给 Measure 会让拖影在空间不足时被裁短一块
                _size = new Size(
                    double.IsNaN(ghost.Width) ? adornedElement.RenderSize.Width : ghost.Width,
                    double.IsNaN(ghost.Height) ? adornedElement.RenderSize.Height : ghost.Height);

                _offset = new TranslateTransform();
                _ghost.RenderTransform = _offset;

                AddVisualChild(_ghost);
                AddLogicalChild(_ghost);
            }

            protected override int VisualChildrenCount => _released ? 0 : 1;

            /// <summary>摘掉子视觉（拖影位图在会话期间会被下一轮拖影复用）</summary>
            public void Release()
            {
                if (_released) { return; }

                RemoveVisualChild(_ghost);
                RemoveLogicalChild(_ghost);
                _released = true;
            }

            /// <summary>移到装饰层内的位置（装饰层已按被装饰元素的左上角对齐，这里传列表坐标即可）</summary>
            public void MoveTo(Point position)
            {
                _offset.X = position.X;
                _offset.Y = position.Y;
            }

            protected override Visual GetVisualChild(int index) => _ghost;

            protected override Size MeasureOverride(Size constraint)
            {
                _ghost.Measure(_size);
                return _size;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                _ghost.Arrange(new Rect(_size));
                return finalSize;
            }
        }

        // ==================== 公共工具 ====================

        private static bool ExecuteReorder(ItemsControl owner, object item, int from, int to, SortableListReorderPhase phase)
        {
            ICommand? command = GetReorderCommand(owner);
            if (command is null) { return false; }

            SortableListReorderRequest request = new() { Item = item, OldIndex = from, NewIndex = to, Phase = phase };
            if (!command.CanExecute(request)) { return false; }

            command.Execute(request);
            return true;
        }

        /// <summary>上溯到本控件生成的行容器（ListBoxItem / ListViewItem / ContentPresenter 都认）</summary>
        private static FrameworkElement? FindContainer(ItemsControl owner, DependencyObject source)
        {
            for (DependencyObject? current = source; current is not null; current = GetParent(current))
            {
                if (ReferenceEquals(current, owner)) { return null; }

                // 生成器反查：只认本控件自己生成的行容器，嵌套列表里的容器会返回 -1
                if (current is FrameworkElement element
                    && owner.ItemContainerGenerator.IndexFromContainer(element) >= 0)
                {
                    return element;
                }
            }

            return null;
        }

        /// <summary>事件源是否落在行内的交互控件上（这类控件要用这个按下，不能拿来拖行）</summary>
        private static bool IsInteractiveSource(DependencyObject source, FrameworkElement container)
        {
            for (DependencyObject? current = source; current is not null; current = GetParent(current))
            {
                if (ReferenceEquals(current, container)) { return false; }

                if (current is ButtonBase or TextBoxBase or ComboBox or ScrollBar or Thumb) { return true; }
            }

            return false;
        }

        /// <summary>
        /// 行容器快照：按元素所在屏的 DPI 放大像素抓取（高分屏上拖影才不会糊），
        /// 图片按 DIP 尺寸排布，宽高与原行一致。
        /// </summary>
        private static Image? CreateSnapshot(FrameworkElement element)
        {
            double width = element.ActualWidth;
            double height = element.ActualHeight;
            if (width <= 0 || height <= 0) { return null; }

            DpiScale dpi = VisualTreeHelper.GetDpi(element);
            RenderTargetBitmap bitmap = new(
                (int)Math.Ceiling(width * dpi.DpiScaleX),
                (int)Math.Ceiling(height * dpi.DpiScaleY),
                96 * dpi.DpiScaleX,
                96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);

            // VisualBrush 的内容空间是「元素父容器的空间」，元素自身带着 VisualOffset：
            // 取景框必须按元素的实际布局偏移摆，写死 (0,0) 就等于只对着首行取景，
            // 其余行的取景框落在元素上方的空白里，抓到的是一张全透明图 ——
            // 表现就是「只有列表第一项拖起来有虚影，别的项什么都没有」。
            Vector offset = VisualTreeHelper.GetOffset(element);
            DrawSnapshot(bitmap, element, offset, width, height);

            // 兜底：万一宿主把内容空间算成元素自身空间（偏移为 0），上面那一帧是全透明的，
            // 换回 (0,0) 取景再抓一次。行样式是实底卡片，中心点全透明只可能是取景没对上。
            if (IsBlank(bitmap))
            {
                bitmap.Clear();
                DrawSnapshot(bitmap, element, default, width, height);
            }

            bitmap.Freeze();

            return new Image
            {
                Source = bitmap,
                Width = width,
                Height = height,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false
            };
        }

        /// <summary>
        /// 把元素画进取景框 <paramref name="origin"/>（宽高 <paramref name="width"/>/<paramref name="height"/>，元素所在空间）。
        /// 走 VisualBrush 而不是直接 RenderTargetBitmap.Render(element)：直接渲染会连祖先的裁剪一起带上
        /// （滚动区里的行会被裁成空图），走取景则只画元素自身这一块画面。
        /// 取景框必须按元素自身的矩形给：默认的 RelativeToBoundingBox 取内容边界，行样式带阴影时
        /// 阴影会把边界撑大，再按 Fill 压回原矩形 → 拖影被压矮。
        /// </summary>
        private static void DrawSnapshot(
            RenderTargetBitmap bitmap, FrameworkElement element, Vector origin, double width, double height)
        {
            DrawingVisual drawing = new();
            using (DrawingContext context = drawing.RenderOpen())
            {
                VisualBrush brush = new(element)
                {
                    Stretch = Stretch.Fill,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(origin.X, origin.Y, width, height)
                };
                context.DrawRectangle(brush, null, new Rect(0, 0, width, height));
            }

            bitmap.Render(drawing);
        }

        /// <summary>快照中心点是否全透明（取到空图的判据）</summary>
        private static bool IsBlank(RenderTargetBitmap bitmap)
        {
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0) { return true; }

            byte[] pixel = new byte[4];
            bitmap.CopyPixels(
                new Int32Rect(bitmap.PixelWidth / 2, bitmap.PixelHeight / 2, 1, 1), pixel, 4, 0);
            return pixel[3] == 0;
        }

        private static ScrollViewer? FindAncestorScrollViewer(DependencyObject current)
        {
            for (DependencyObject? parent = GetParent(current); parent is not null; parent = GetParent(parent))
            {
                if (parent is ScrollViewer viewer) { return viewer; }
            }

            return null;
        }

        /// <summary>补间时长：默认跟 MotionManager 的局部定值档；动画总闸关闭时为零长</summary>
        private static TimeSpan ResolveShiftSpan(DependencyObject element)
        {
            if (!MotionManager.ShouldAnimate) { return TimeSpan.Zero; }

            Duration duration = GetShiftDuration(element);
            TimeSpan span = duration.HasTimeSpan ? duration.TimeSpan : MotionManager.LocalTimeSpan;
            return span > TimeSpan.Zero ? span : TimeSpan.Zero;
        }

        /// <summary>可视树优先，ContentElement（如 TextBlock 内的 Run）等不在可视树上的节点退回逻辑树</summary>
        private static DependencyObject? GetParent(DependencyObject current)
        {
            if (current is Visual)
            {
                DependencyObject? visualParent = VisualTreeHelper.GetParent(current);
                if (visualParent is not null) { return visualParent; }
            }

            return LogicalTreeHelper.GetParent(current);
        }
    }
}
