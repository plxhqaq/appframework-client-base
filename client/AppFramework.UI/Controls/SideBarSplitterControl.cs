using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 侧栏分隔条：贴在目标面板边缘的窄槽（槽的边缘线就是面板的边框），左右拖动调整面板宽度。
    /// 默认还带「单击开合」「拖到最小宽以下收起」，可用 <see cref="IsCollapsible"/> 关掉。
    /// </summary>
    /// <remarks>
    /// 为什么不用 GridSplitter：GridSplitter 只会拖动、且要求与目标同处一个 Grid 的列内并由 Grid 测量决定宽度；
    /// 本场景里面板列是 Auto、宽度由分隔条直接写 <see cref="TargetElement"/>.Width，
    /// 还要求「收起态向右拖动重新拉出」与「单击开合」，状态都得自己维护，故自绘。
    ///
    /// 两个使用方（同一个控件、不同配置）：
    ///   · 左侧菜单栏与右侧日志面板：单击开合（<see cref="IsCollapsible"/> = true，默认），
    ///     <see cref="LineSide"/> 分别取 Left / Right，日志条另一路径是状态栏按钮绑 <see cref="IsPanelVisible"/>；
    ///   · 记录查询预览条：<see cref="IsCollapsible"/> = false，只调宽、不参与开合（开合归 OverlayTransitionHost）。
    ///
    /// 视觉（全部自绘，不带 ControlTemplate）：
    ///   · 基础分割线画在面板那一侧的槽缘（左侧栏画 x = 0…1、右侧日志面板画右缘），因此天然贴住面板、充当它的边框；
    ///     颜色取 <see cref="LineBrush"/>（样式里绑 BorderBrush，与底部状态栏上边框同色，比 SplitBrush 醒目）；
    ///   · 收起态不画基础线（此时槽贴在应用左缘，留一条线反而像窗口边框），悬浮高亮仍然保留；
    ///   · 悬浮/拖动时在 x = 0…2 画一条主色竖条，以鼠标所在高度为峰值、向上下线性渐变回分割线色；
    ///     峰值位置靠重绘跟随鼠标，淡入淡出走 AccentOpacity 动画（时长取 MotionManager 档位）。
    ///
    /// 三个必须守住的实现点（改动前先读）：
    ///   1. 鼠标位移取【窗口坐标】：分隔条本身随侧栏一起右移，用自身坐标会把自身位移算进 dx，形成反馈环、拖不动；
    ///   2. 拖动前必须 BeginAnimation(WidthProperty, null) 并把 Width 固化为当前 ActualWidth：
    ///      故事板动画优先级高于本地值，不清掉的话拖动赋值被动画压住（表现为拖不动）；
    ///   3. 单击动画的 Completed 里先写本地值再清动画：只清动画会让宽度瞬间回弹到动画开始前的旧值。
    /// </remarks>
    public class SideBarSplitterControl : Control
    {
        /// <summary>基础分割线宽度（贴左缘，视觉上就是侧栏的右边框）。</summary>
        private const double LineWidth = 1d;

        /// <summary>悬浮/拖动高亮条宽度（同样贴左缘，压在基础线上）。</summary>
        private const double HoverWidth = 2d;

        /// <summary>悬浮高亮的扩散半径（像素）：只在鼠标上下这一段内发光，其余落回分割线色。</summary>
        private const double GlowRadius = 60d;

        /// <summary>收起滞回（像素）：拖到最小宽后还要再往里拖这么多才真正收起，中间留一段停在最小宽的平台。</summary>
        private const double CollapseHysteresis = 50d;

        /// <summary>展开滞回（像素）：收起态必须向外拖出这么多才展开，避免轻碰就弹出来。</summary>
        private const double ExpandHysteresis = 50d;

        /// <summary>被调整宽度的元素（通常绑定到面板实例：TargetElement="{Binding ElementName=SideMenuControl}"）。</summary>
        public static readonly DependencyProperty TargetElementProperty = DependencyProperty.Register(
            nameof(TargetElement), typeof(FrameworkElement), typeof(SideBarSplitterControl),
            new PropertyMetadata(null, OnTargetElementChanged));

        /// <summary>基础分割线贴哪一侧：Left = 贴左缘（左侧栏用），Right = 贴右缘（右侧日志面板用，线即面板左边框）。</summary>
        public static readonly DependencyProperty LineSideProperty = DependencyProperty.Register(
            nameof(LineSide), typeof(SplitterLineSide), typeof(SideBarSplitterControl),
            new FrameworkPropertyMetadata(SplitterLineSide.Left, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>
        /// 是否允许收起：false 时单击不开合、拖到最小宽也不再往 0 收，宽度只在 [MinExpandedWidth, MaxExpandedWidth] 内变化。
        /// 记录查询的预览条为 false——它的开合归 OverlayTransitionHost，分隔条只负责调宽。
        /// </summary>
        public static readonly DependencyProperty IsCollapsibleProperty = DependencyProperty.Register(
            nameof(IsCollapsible), typeof(bool), typeof(SideBarSplitterControl),
            new PropertyMetadata(true));

        /// <summary>
        /// 面板是否可见（可由外部双向绑定，如日志面板绑状态栏按钮）。
        /// 变化时以动画切到 0 或回到上次宽度；用户点击开合时也会经 SetCurrentValue 回写，保证按钮按下态同步。
        /// </summary>
        public static readonly DependencyProperty IsPanelVisibleProperty = DependencyProperty.Register(
            nameof(IsPanelVisible), typeof(bool), typeof(SideBarSplitterControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsPanelVisibleChanged));

        /// <summary>初始宽度（同时作为展开宽度的会话内初值）。</summary>
        public static readonly DependencyProperty InitialWidthProperty = DependencyProperty.Register(
            nameof(InitialWidth), typeof(double), typeof(SideBarSplitterControl),
            new PropertyMetadata(200d, OnInitialWidthChanged));

        /// <summary>展开态最小宽度：拖到此值以下自动收起；收起态拖出时的起点宽度。</summary>
        public static readonly DependencyProperty MinExpandedWidthProperty = DependencyProperty.Register(
            nameof(MinExpandedWidth), typeof(double), typeof(SideBarSplitterControl),
            new PropertyMetadata(200d));

        /// <summary>展开态最大宽度：拖到此值后不再变宽。</summary>
        public static readonly DependencyProperty MaxExpandedWidthProperty = DependencyProperty.Register(
            nameof(MaxExpandedWidth), typeof(double), typeof(SideBarSplitterControl),
            new PropertyMetadata(400d));

        /// <summary>基础分割线画刷（样式绑定 BorderBrush：与底部状态栏上边框同色）。</summary>
        public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
            nameof(LineBrush), typeof(Brush), typeof(SideBarSplitterControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>悬浮/拖动高亮画刷（样式绑定 PrimaryBrush）。</summary>
        public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
            nameof(AccentBrush), typeof(Brush), typeof(SideBarSplitterControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly DependencyPropertyKey IsCollapsedPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsCollapsed), typeof(bool), typeof(SideBarSplitterControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>侧栏是否处于收起态（本控件自己维护，供绘制与提示文案切换使用）。</summary>
        public static readonly DependencyProperty IsCollapsedProperty = IsCollapsedPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey IsDraggingPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsDragging), typeof(bool), typeof(SideBarSplitterControl), new PropertyMetadata(false));

        /// <summary>是否正在拖动（拖动期间鼠标移出控件也不淡出高亮）。</summary>
        public static readonly DependencyProperty IsDraggingProperty = IsDraggingPropertyKey.DependencyProperty;

        /// <summary>高亮整体不透明度（0…1，悬浮淡入、离开淡出；AffectsRender 保证动画逐帧重绘）。</summary>
        private static readonly DependencyProperty AccentOpacityProperty = DependencyProperty.Register(
            "AccentOpacity", typeof(double), typeof(SideBarSplitterControl),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>展开宽度的会话内记忆值（收起后再展开回到这里）。</summary>
        private double _lastExpandedWidth = 200d;

        /// <summary>按下时的窗口坐标 X（窗口本身不动，只有分隔条随侧栏移动，故取窗口坐标才稳）。</summary>
        private double _dragOriginX;

        /// <summary>按下时的起始宽度：展开态取真实宽度，收起态取 MinExpandedWidth。</summary>
        private double _dragStartWidth;

        /// <summary>高亮峰值在整条槽上的相对位置（0 = 顶端、1 = 底端），由鼠标高度换算。</summary>
        private double _hoverRatio = 0.5d;

        /// <summary>鼠标是否仍处于本控件按下后的未抬起状态。</summary>
        private bool _mouseDown;

        /// <summary>本次按下是否已越过拖动阈值（决定抬起时走「单击开合」还是「拖动收尾」）。</summary>
        private bool _isDragging;

        /// <summary>按下时缓存所属窗口，供整段手势期间换算坐标（避免每次 GetWindow 遍历）。</summary>
        private Window? _window;

        /// <summary>被调整宽度的元素。</summary>
        public FrameworkElement? TargetElement
        {
            get { return (FrameworkElement?)GetValue(TargetElementProperty); }
            set { SetValue(TargetElementProperty, value); }
        }

        /// <summary>基础分割线贴哪一侧。</summary>
        public SplitterLineSide LineSide
        {
            get { return (SplitterLineSide)GetValue(LineSideProperty); }
            set { SetValue(LineSideProperty, value); }
        }

        /// <summary>是否允许单击开合与拖到收起。</summary>
        public bool IsCollapsible
        {
            get { return (bool)GetValue(IsCollapsibleProperty); }
            set { SetValue(IsCollapsibleProperty, value); }
        }

        /// <summary>面板是否可见（外部显隐开关）。</summary>
        public bool IsPanelVisible
        {
            get { return (bool)GetValue(IsPanelVisibleProperty); }
            set { SetValue(IsPanelVisibleProperty, value); }
        }

        /// <summary>初始宽度。</summary>
        public double InitialWidth
        {
            get { return (double)GetValue(InitialWidthProperty); }
            set { SetValue(InitialWidthProperty, value); }
        }

        /// <summary>展开态最小宽度。</summary>
        public double MinExpandedWidth
        {
            get { return (double)GetValue(MinExpandedWidthProperty); }
            set { SetValue(MinExpandedWidthProperty, value); }
        }

        /// <summary>展开态最大宽度。</summary>
        public double MaxExpandedWidth
        {
            get { return (double)GetValue(MaxExpandedWidthProperty); }
            set { SetValue(MaxExpandedWidthProperty, value); }
        }

        /// <summary>基础分割线画刷。</summary>
        public Brush? LineBrush
        {
            get { return (Brush?)GetValue(LineBrushProperty); }
            set { SetValue(LineBrushProperty, value); }
        }

        /// <summary>悬浮/拖动高亮画刷。</summary>
        public Brush? AccentBrush
        {
            get { return (Brush?)GetValue(AccentBrushProperty); }
            set { SetValue(AccentBrushProperty, value); }
        }

        /// <summary>侧栏是否处于收起态。</summary>
        public bool IsCollapsed
        {
            get { return (bool)GetValue(IsCollapsedProperty); }
            private set { SetValue(IsCollapsedPropertyKey, value); }
        }

        /// <summary>是否正在拖动。</summary>
        public bool IsDragging
        {
            get { return (bool)GetValue(IsDraggingProperty); }
            private set { SetValue(IsDraggingPropertyKey, value); }
        }

        private double AccentOpacity
        {
            get { return (double)GetValue(AccentOpacityProperty); }
        }

        /// <inheritdoc />
        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);

            double width = ActualWidth;
            double height = ActualHeight;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            // 透明底也必须画：否则只有画出来的 1~2px 竖线能命中，空白处点不到
            if (Background != null)
            {
                drawingContext.DrawRectangle(Background, null, new Rect(0, 0, width, height));
            }

            // 竖向边界对齐设备像素，1px 线在高 DPI 下不发虚（GuidelineSet 只接 double[]，不接 DoubleCollection）
            bool lineOnRight = LineSide == SplitterLineSide.Right;
            drawingContext.PushGuidelineSet(new GuidelineSet(
                lineOnRight
                    ? new[] { 0d, width - HoverWidth, width - LineWidth, width }
                    : new[] { 0d, LineWidth, HoverWidth, width },
                null));

            // 基础线贴向面板那一侧：左侧栏画左缘、右侧日志面板画右缘（线即面板边框）
            double lineX = lineOnRight ? width - LineWidth : 0d;
            double hoverX = lineOnRight ? width - HoverWidth : 0d;

            // 收起态不画基础线（槽贴在应用左缘时，这条线会被误读成窗口边框）
            if (!IsCollapsed && LineBrush is Brush lineBrush)
            {
                drawingContext.DrawRectangle(lineBrush, null, new Rect(lineX, 0, LineWidth, height));
            }

            double accentOpacity = AccentOpacity;
            if (accentOpacity > 0.004 && AccentBrush is Brush accentBrush)
            {
                var hoverBounds = new Rect(hoverX, 0, HoverWidth, height);
                Brush? hoverBrush = CreateHoverBrush(LineBrush, accentBrush, _hoverRatio, height, accentOpacity);
                if (hoverBrush != null)
                {
                    drawingContext.DrawRectangle(hoverBrush, null, hoverBounds);
                }
                else
                {
                    // 主色不是纯色画刷（理论上不会出现）：退化为整条纯色高亮，不做渐变
                    drawingContext.PushOpacity(accentOpacity);
                    drawingContext.DrawRectangle(accentBrush, null, hoverBounds);
                    drawingContext.Pop();
                }
            }

            drawingContext.Pop();
        }

        /// <inheritdoc />
        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);

            UpdateHoverRatio(e);
            AnimateAccent(1d);
        }

        /// <inheritdoc />
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);

            // 拖动中鼠标可能已移出控件（捕获仍在），此时保持高亮，松手后由 ResetGesture 收尾
            if (_isDragging)
            {
                return;
            }

            AnimateAccent(0d);
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            FrameworkElement? target = TargetElement;
            if (target == null)
            {
                return;
            }

            _window = Window.GetWindow(this);
            _dragOriginX = e.GetPosition(_window ?? (IInputElement)this).X;

            // 展开态按下时记住当前真实宽度（可能是上一次拖动或单击动画的结果）
            if (!IsCollapsed && target.ActualWidth > 0)
            {
                _lastExpandedWidth = target.ActualWidth;
            }

            // 收起态从 0 开始算：真实宽度为 0，后面的展开分支用 ExpandHysteresis 单独把关
            _dragStartWidth = target.ActualWidth;
            _mouseDown = true;
            _isDragging = false;

            UpdateHoverRatio(e);
            AnimateAccent(1d);

            CaptureMouse();
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            // 高亮峰值跟随鼠标：未按下时也要更新（悬浮效果）
            UpdateHoverRatio(e);

            FrameworkElement? target = TargetElement;
            if (!_mouseDown || target == null || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            // 不可收起的面板一旦处于收起态（宽度 0），拖动会把宽度从 0 钳到 MinExpandedWidth，
            // 出现"看着 240 宽但 IsPanelVisible 仍为 false"的错位状态；这种时候只认单击/状态栏按钮
            if (IsCollapsed && !IsCollapsible)
            {
                return;
            }

            double currentX = e.GetPosition(_window ?? (IInputElement)this).X;

            // 坐标差要换算成“宽度变化量”：面板在右侧时（日志条）鼠标右移 = 面板变窄，方向相反
            double deltaX = (currentX - _dragOriginX) * (LineSide == SplitterLineSide.Right ? -1d : 1d);

            if (!_isDragging)
            {
                // 系统拖动阈值以内的抖动算单击，避免手抖把开合变成改宽
                if (Math.Abs(deltaX) < SystemParameters.MinimumHorizontalDragDistance)
                {
                    return;
                }

                _isDragging = true;
                IsDragging = true;

                // 故事板优先于本地值：先清动画（清完属性回到基础值），再把宽度固化成当前可见宽度
                target.BeginAnimation(WidthProperty, null);
                target.Width = target.ActualWidth;
            }

            if (IsCollapsed)
            {
                // 收起态：向外拖出 ExpandHysteresis 的“启动段”才展开，且展开即回默认宽度（不是最小宽）
                // （能进入收起态就说明 IsCollapsible=true；不可收起的面板永远走下面的拖宽分支）
                if (deltaX < ExpandHysteresis)
                {
                    return;
                }

                double expandedWidth = ClampExpanded(InitialWidth);
                target.Width = expandedWidth;
                SetCollapsedState(false);
                _lastExpandedWidth = expandedWidth;

                // 以当前位置为新原点：越过阈值后继续拖仍然连续（当前点对应默认宽）
                _dragOriginX = currentX;
                _dragStartWidth = expandedWidth;
                return;
            }

            double desired = _dragStartWidth + deltaX;

            // 拖到最小宽后再往里拖 CollapseHysteresis 才收起：中间那段停在最小宽，
            // 可以停在最小宽（复位宽度）而不一碰就收起。
            // IsCollapsible=false（日志面板）时去掉这个收起分支，宽度直接钳在最小宽
            if (IsCollapsible && desired < MinExpandedWidth - CollapseHysteresis)
            {
                target.Width = 0d;
                SetCollapsedState(true);

                // 以收起处为新原点：由此再向右拖需要重新走完展开滞回
                _dragOriginX = currentX;
                _dragStartWidth = 0d;
                return;
            }

            double width = ClampExpanded(desired);
            target.Width = width;
            _lastExpandedWidth = width;
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);

            FrameworkElement? target = TargetElement;

            if (target != null)
            {
                if (!_isDragging)
                {
                    // 未越过拖动阈值 = 单击：收起/展开切换（不可收起的面板忽略单击）
                    if (IsCollapsible)
                    {
                        Toggle(target);
                    }
                }
                else if (IsCollapsed)
                {
                    target.Width = 0d;
                }
                else
                {
                    // 拖动收尾钳制：把最终宽度收回 [Min, Max]
                    double width = ClampExpanded(GetCurrentWidth(target));
                    target.Width = width;
                    _lastExpandedWidth = width;
                }
            }

            ResetGesture();
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);

            // 半途丢捕获（弹窗、Alt+Tab 等）必须复位，否则会卡在“按下”状态、后续单击被当成拖动
            ResetGesture();
        }

        private static void OnTargetElementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not SideBarSplitterControl splitter || e.NewValue is not FrameworkElement target)
            {
                return;
            }

            splitter._lastExpandedWidth = splitter.ClampExpanded(splitter.InitialWidth);

            // 初始隐藏的面板（日志）无条件落 0：绑定解析可能晚于首轮布局，
            // 用 ActualWidth<=0 判“尚未布局”会漏掉，面板就会以 Stretch 撑满整列（表现为启动即打开且很宽）
            if (!splitter.IsPanelVisible)
            {
                splitter.SetCollapsedImmediate(target, true);
                return;
            }

            // 可见面板未显式给过宽度（NaN）时补初值，保证首次渲染即为展开态
            if (double.IsNaN(target.Width) && target.ActualWidth <= 0)
            {
                target.Width = splitter._lastExpandedWidth;
            }
        }

        /// <summary>外部显隐开关变化：目标已就绪时直接跑开合动画；未就绪则留给 OnTargetElementChanged 给初值。</summary>
        private static void OnIsPanelVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not SideBarSplitterControl splitter)
            {
                return;
            }

            FrameworkElement? target = splitter.TargetElement;
            if (target == null)
            {
                return;
            }

            bool collapse = !(bool)e.NewValue;

            // 窗口还没显示（目标未 Loaded）时直接落位：否则会先看见面板展开一帧再收起
            if (!target.IsLoaded)
            {
                splitter.SetCollapsedImmediate(target, collapse);
                return;
            }

            splitter.SetCollapsed(target, collapse);
        }

        private static void OnInitialWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SideBarSplitterControl splitter)
            {
                splitter._lastExpandedWidth = splitter.ClampExpanded((double)e.NewValue);
            }
        }

        /// <summary>按鼠标高度换算高亮峰值位置，并请求重绘（阈值过滤，避免逐像素重绘）。</summary>
        private void UpdateHoverRatio(MouseEventArgs e)
        {
            double height = ActualHeight;
            if (height <= 0)
            {
                return;
            }

            double ratio = Math.Clamp(e.GetPosition(this).Y / height, 0d, 1d);
            if (Math.Abs(ratio - _hoverRatio) < 0.002)
            {
                return;
            }

            _hoverRatio = ratio;
            InvalidateVisual();
        }

        /// <summary>高亮淡入淡出：进入用 mid 档、离开用 fast 档，与全站 hover 节奏一致。</summary>
        private void AnimateAccent(double to)
        {
            var animation = new DoubleAnimation
            {
                To = to,
                Duration = to > 0 ? MotionManager.MidDuration : MotionManager.FastDuration,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd,
            };

            BeginAnimation(AccentOpacityProperty, animation);
        }

        /// <summary>
        /// 构造悬浮高亮渐变：只在鼠标上下 <see cref="GlowRadius"/> 像素内从主色淡回分割线色，
        /// 其余部分保持分割线色（与基础线同一颜色，视觉上仍是同一条线）。
        /// 颜色 alpha 再乘 AccentOpacity，从而复用同一套画刷完成淡入淡出。
        /// </summary>
        private static Brush? CreateHoverBrush(Brush? lineBrush, Brush accentBrush, double peakRatio, double height, double opacity)
        {
            if (accentBrush is not SolidColorBrush accent)
            {
                return null;
            }

            Color accentColor = WithOpacity(accent.Color, opacity);

            // 没有边框色可比对时两端透明，等价于只剩鼠标附近一点主色
            Color edgeColor = lineBrush is SolidColorBrush line
                ? WithOpacity(line.Color, opacity)
                : accentColor;

            double peakY = Math.Clamp(peakRatio, 0d, 1d) * height;
            double glow = Math.Min(GlowRadius, Math.Max(height / 2d, 1d));
            double shoulder = glow * 0.4d;
            Color shoulderColor = Blend(edgeColor, accentColor, 0.45d);

            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
            };
            gradient.GradientStops.Add(new GradientStop(edgeColor, Normalize(peakY - glow, height)));
            gradient.GradientStops.Add(new GradientStop(shoulderColor, Normalize(peakY - shoulder, height)));
            gradient.GradientStops.Add(new GradientStop(accentColor, Normalize(peakY, height)));
            gradient.GradientStops.Add(new GradientStop(shoulderColor, Normalize(peakY + shoulder, height)));
            gradient.GradientStops.Add(new GradientStop(edgeColor, Normalize(peakY + glow, height)));
            gradient.Freeze();
            return gradient;
        }

        /// <summary>像素位置换算成 0…1 的渐变偏移（越界钳制）。</summary>
        private static double Normalize(double offset, double height)
        {
            return Math.Clamp(offset / height, 0d, 1d);
        }

        /// <summary>两色线性混合（含 alpha），用于渐变肩部过渡。</summary>
        private static Color Blend(Color from, Color to, double amount)
        {
            double t = Math.Clamp(amount, 0d, 1d);
            return Color.FromArgb(
                (byte)Math.Round(from.A + (to.A - from.A) * t),
                (byte)Math.Round(from.R + (to.R - from.R) * t),
                (byte)Math.Round(from.G + (to.G - from.G) * t),
                (byte)Math.Round(from.B + (to.B - from.B) * t));
        }

        /// <summary>按整体不透明度缩放颜色 alpha（不改原画刷，避免影响共享的主题画刷实例）。</summary>
        private static Color WithOpacity(Color color, double opacity)
        {
            byte alpha = (byte)Math.Round(color.A * Math.Clamp(opacity, 0d, 1d));
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        /// <summary>不带动画地直接落到目标宽度（启动阶段用，避免首帧闪一下）。</summary>
        private void SetCollapsedImmediate(FrameworkElement target, bool collapse)
        {
            target.BeginAnimation(WidthProperty, null);
            target.Width = collapse ? 0d : ClampExpanded(_lastExpandedWidth);
            SetCollapsedState(collapse);
        }

        /// <summary>
        /// 收起/展开：从当前可见宽度动画到目标宽度。
        /// 收起前先记住当前宽度，展开回到这里（拖动改过宽也记得住）。
        /// </summary>
        private void SetCollapsed(FrameworkElement target, bool collapse)
        {
            if (IsCollapsed == collapse)
            {
                return;
            }

            double from = target.ActualWidth;
            if (collapse)
            {
                double current = GetCurrentWidth(target);
                if (current > 0)
                {
                    _lastExpandedWidth = current;
                }
            }

            double to = collapse ? 0d : ClampExpanded(_lastExpandedWidth);
            SetCollapsedState(collapse);

            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = MotionManager.SlowDuration,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd,
            };

            animation.Completed += (_, _) =>
            {
                // 先写本地值再清动画：只清动画会让宽度瞬间回弹到动画开始前的旧值
                target.Width = to;
                target.BeginAnimation(WidthProperty, null);
            };

            target.BeginAnimation(WidthProperty, animation);
        }

        /// <summary>
        /// 写入收起状态并同步外部显隐开关。
        /// 用 SetCurrentValue 而非 SetValue：后者会把外部双向绑定整个替换掉。
        /// </summary>
        private void SetCollapsedState(bool collapsed)
        {
            IsCollapsed = collapsed;
            SetCurrentValue(IsPanelVisibleProperty, !collapsed);
        }

        /// <summary>单击开合：状态翻转（不可收起的面板不会走到这里）。</summary>
        private void Toggle(FrameworkElement target)
        {
            SetCollapsed(target, !IsCollapsed);
        }

        /// <summary>把宽度钳到 [MinExpandedWidth, MaxExpandedWidth]（容忍配置反了的情况）。</summary>
        private double ClampExpanded(double width)
        {
            double min = MinExpandedWidth;
            double max = Math.Max(min, MaxExpandedWidth);
            return Math.Min(Math.Max(width, min), max);
        }

        /// <summary>取目标当前宽度：拖动期间宽度是本地值，优先用它；缺失时退回实测宽度。</summary>
        private static double GetCurrentWidth(FrameworkElement target)
        {
            return double.IsNaN(target.Width) ? target.ActualWidth : target.Width;
        }

        /// <summary>复位手势状态并释放捕获。</summary>
        private void ResetGesture()
        {
            _mouseDown = false;
            if (IsDragging)
            {
                IsDragging = false;
            }

            _isDragging = false;
            _window = null;

            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }

            // 松手时鼠标已不在控件上（拖到远处再松开）：补一次淡出
            if (!IsMouseOver)
            {
                AnimateAccent(0d);
            }
        }
    }

    /// <summary>基础分割线贴向分隔槽的哪一侧（即目标面板在哪边）。</summary>
    public enum SplitterLineSide
    {
        /// <summary>贴左缘：面板在左侧（如左侧菜单栏）。</summary>
        Left,

        /// <summary>贴右缘：面板在右侧（如右侧日志面板）。</summary>
        Right,
    }
}
