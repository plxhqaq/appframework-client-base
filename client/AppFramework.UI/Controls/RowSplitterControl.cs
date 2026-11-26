using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 横向分隔条：夹在上下两块之间的一条窄槽，上下拖动改变下方目标元素的高度。
    /// </summary>
    /// <remarks>
    /// 为什么不用 GridSplitter：GridSplitter 要求与目标同处一个 Grid 的行列内、由 Grid 测量决定尺寸，
    /// 本场景里下方图表面板高度是「会话内记忆的可拖拽值」（要能双向绑定到 VM、重开窗口沿用），
    /// 由分隔条直接把高度写进 <see cref="TargetHeight"/> 更直接，且与 <see cref="SideBarSplitterControl"/> 同一套自绘语言。
    ///
    /// 视觉（全部自绘，不带 ControlTemplate）：
    ///   · 槽中间画一条 1px 基础线，即上下两块的分界；
    ///   · 悬浮/拖动时在槽中间画 2px 主色横条，以鼠标所在横坐标为峰值、向左右线性渐变回分割线色，
    ///     峰值位置靠重绘跟随鼠标，淡入淡出走 AccentOpacity 动画（时长取 MotionManager 档位）。
    ///
    /// 三个必须守住的实现点（改动前先读）：
    ///   1. 鼠标位移取【窗口坐标】：下方目标变高时本控件会被顶上去，用自身坐标会把自身位移算进 dy，形成反馈环、拖不动；
    ///   2. 高度只经 <see cref="TargetHeight"/> 落到目标：目标元素上不要再绑 Height，
    ///      代码写 Height 会把绑定整个顶掉（表现为拖一次之后绑定失效）；
    ///   3. 折叠/恢复只能改 <see cref="TargetHeight"/>（0 或可用高度），不能直接写目标 Height，
    ///      否则两向绑定被顶掉、VM 记忆值就失联了。
    ///
    /// 可折叠（两侧语义对称，都是「拖回即恢复」）：
    ///   · 向上拖过 <c>MaxTargetHeight</c>（或超出 <see cref="HostElement"/> 可用高度减 <see cref="MinLeadingHeight"/>）
    ///     后再多拖 <see cref="CollapseDistance"/>，上（前导）区折叠、下方目标铺满；
    ///   · 向下拖过 <see cref="MinTargetHeight"/> 后再多拖 <see cref="CollapseDistance"/>，下方目标折叠为 0；
    ///   · 折叠后按指针反向位移超过 <see cref="CollapseDistance"/> 恢复：拖回即回到最小/最大合法尺寸。
    /// 没有「单击开合」语义：单击不动不会改变布局。
    /// </remarks>
    public class RowSplitterControl : Control
    {
        /// <summary>基础分割线粗细（槽中线，即上下两块的分界）。</summary>
        private const double LineWidth = 1d;

        /// <summary>悬浮/拖动高亮条粗细（压在中线上）。</summary>
        private const double HoverWidth = 2d;

        /// <summary>悬浮高亮的扩散半径（像素）：只在鼠标左右这一段内发光，其余落回分割线色。</summary>
        private const double GlowRadius = 60d;

        /// <summary>槽的默认高度（拖动热区：6px 既能点中也不占版面）。</summary>
        private const double DefaultThickness = 6d;

        /// <summary>被调整高度的元素（通常绑定到下方图表面板实例）。</summary>
        public static readonly DependencyProperty TargetElementProperty = DependencyProperty.Register(
            nameof(TargetElement), typeof(FrameworkElement), typeof(RowSplitterControl),
            new PropertyMetadata(null, OnTargetElementChanged));

        /// <summary>
        /// 目标元素高度（双向绑定到 VM 的图表面板高度：拖动即写，重开窗口沿用）。
        /// 目标元素的 Height 由本控件写入，请勿在目标上再绑 Height。
        /// </summary>
        public static readonly DependencyProperty TargetHeightProperty = DependencyProperty.Register(
            nameof(TargetHeight), typeof(double), typeof(RowSplitterControl),
            new FrameworkPropertyMetadata(260d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTargetHeightChanged));

        /// <summary>目标高度下限（拖到此值后不再变矮）。</summary>
        public static readonly DependencyProperty MinTargetHeightProperty = DependencyProperty.Register(
            nameof(MinTargetHeight), typeof(double), typeof(RowSplitterControl),
            new PropertyMetadata(160d));

        /// <summary>目标高度上限（拖到此值后不再变高）。</summary>
        public static readonly DependencyProperty MaxTargetHeightProperty = DependencyProperty.Register(
            nameof(MaxTargetHeight), typeof(double), typeof(RowSplitterControl),
            new PropertyMetadata(560d));

        /// <summary>
        /// 分区容器（通常绑定到包住上下两块的 Grid）：用它的实际高度算「目标最多能有多高」，
        /// 即 <c>可用高度 - MinLeadingHeight</c>。为空时退回 <see cref="MaxTargetHeight"/>。
        /// </summary>
        public static readonly DependencyProperty HostElementProperty = DependencyProperty.Register(
            nameof(HostElement), typeof(FrameworkElement), typeof(RowSplitterControl),
            new PropertyMetadata(null, OnHostElementChanged));

        /// <summary>前导（上方）区域的最小高度：目标最多只能长到「可用高度 - 该值」。</summary>
        public static readonly DependencyProperty MinLeadingHeightProperty = DependencyProperty.Register(
            nameof(MinLeadingHeight), typeof(double), typeof(RowSplitterControl), new PropertyMetadata(120d));

        /// <summary>越过最小/最大边界后还要多拖多少像素才折叠（避免贴边就塌）。</summary>
        public static readonly DependencyProperty CollapseDistanceProperty = DependencyProperty.Register(
            nameof(CollapseDistance), typeof(double), typeof(RowSplitterControl), new PropertyMetadata(48d));

        /// <summary>前导（上方）区域是否已折叠（目标铺满可用高度）。</summary>
        public static readonly DependencyProperty IsLeadingCollapsedProperty = DependencyProperty.Register(
            nameof(IsLeadingCollapsed), typeof(bool), typeof(RowSplitterControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>目标（下方）区域是否已折叠（高度 0）。</summary>
        public static readonly DependencyProperty IsTargetCollapsedProperty = DependencyProperty.Register(
            nameof(IsTargetCollapsed), typeof(bool), typeof(RowSplitterControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>基础分割线画刷（样式绑定 BorderBrush：与卡片描边同色）。</summary>
        public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
            nameof(LineBrush), typeof(Brush), typeof(RowSplitterControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>悬浮/拖动高亮画刷（样式绑定 PrimaryBrush）。</summary>
        public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
            nameof(AccentBrush), typeof(Brush), typeof(RowSplitterControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly DependencyPropertyKey IsDraggingPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsDragging), typeof(bool), typeof(RowSplitterControl), new PropertyMetadata(false));

        /// <summary>是否正在拖动（拖动期间鼠标移出控件也不淡出高亮）。</summary>
        public static readonly DependencyProperty IsDraggingProperty = IsDraggingPropertyKey.DependencyProperty;

        /// <summary>高亮整体不透明度（0…1，悬浮淡入、离开淡出；AffectsRender 保证动画逐帧重绘）。</summary>
        private static readonly DependencyProperty AccentOpacityProperty = DependencyProperty.Register(
            "AccentOpacity", typeof(double), typeof(RowSplitterControl),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>按下时的窗口坐标 Y（本控件随目标变高而上移，故取窗口坐标才稳）。</summary>
        private double _dragOriginY;

        /// <summary>按下时的起始高度（越过拖动阈值时重新取值，避免阈值段被吞掉一截）。</summary>
        private double _dragStartHeight;

        /// <summary>进入折叠态时的窗口坐标 Y（折叠后按指针位移判定恢复，避免同一 raw 反复命中两个分支）。</summary>
        private double _collapseAnchorY;

        /// <summary>高亮峰值在整条槽上的相对位置（0 = 左端、1 = 右端），由鼠标横坐标换算。</summary>
        private double _hoverRatio = 0.5d;

        /// <summary>鼠标是否仍处于本控件按下后的未抬起状态。</summary>
        private bool _mouseDown;

        /// <summary>本次按下是否已越过拖动阈值。</summary>
        private bool _isDragging;

        /// <summary>按下时缓存所属窗口，供整段手势期间换算坐标（避免每次 GetWindow 遍历）。</summary>
        private Window? _window;

        /// <summary>
        /// 建立分隔条：默认 6px 高、上下调整光标、透明底（透明底才吃命中，否则只有画出来的 1~2px 能点）。
        /// </summary>
        public RowSplitterControl()
        {
            Height = DefaultThickness;
            Cursor = Cursors.SizeNS;
            SnapsToDevicePixels = true;

            // 透明底（而非 null）：null 画刷不参与命中测试，槽里除了画出来的线之外都点不到
            Background = Brushes.Transparent;
        }

        /// <summary>被调整高度的元素。</summary>
        public FrameworkElement? TargetElement
        {
            get { return (FrameworkElement?)GetValue(TargetElementProperty); }
            set { SetValue(TargetElementProperty, value); }
        }

        /// <summary>目标元素高度（写在这里，由控件落到目标元素上）。</summary>
        public double TargetHeight
        {
            get { return (double)GetValue(TargetHeightProperty); }
            set { SetValue(TargetHeightProperty, value); }
        }

        /// <summary>目标高度下限。</summary>
        public double MinTargetHeight
        {
            get { return (double)GetValue(MinTargetHeightProperty); }
            set { SetValue(MinTargetHeightProperty, value); }
        }

        /// <summary>目标高度上限。</summary>
        public double MaxTargetHeight
        {
            get { return (double)GetValue(MaxTargetHeightProperty); }
            set { SetValue(MaxTargetHeightProperty, value); }
        }

        /// <summary>分区容器（算可用高度用）。</summary>
        public FrameworkElement? HostElement
        {
            get { return (FrameworkElement?)GetValue(HostElementProperty); }
            set { SetValue(HostElementProperty, value); }
        }

        /// <summary>前导（上方）区域最小高度。</summary>
        public double MinLeadingHeight
        {
            get { return (double)GetValue(MinLeadingHeightProperty); }
            set { SetValue(MinLeadingHeightProperty, value); }
        }

        /// <summary>折叠需要额外拖过的距离。</summary>
        public double CollapseDistance
        {
            get { return (double)GetValue(CollapseDistanceProperty); }
            set { SetValue(CollapseDistanceProperty, value); }
        }

        /// <summary>前导（上方）区域是否已折叠。</summary>
        public bool IsLeadingCollapsed
        {
            get { return (bool)GetValue(IsLeadingCollapsedProperty); }
            set { SetValue(IsLeadingCollapsedProperty, value); }
        }

        /// <summary>目标（下方）区域是否已折叠。</summary>
        public bool IsTargetCollapsed
        {
            get { return (bool)GetValue(IsTargetCollapsedProperty); }
            set { SetValue(IsTargetCollapsedProperty, value); }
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

            // 透明底也必须画：否则只有画出来的 1~2px 横线能命中，空白处点不到
            if (Background != null)
            {
                drawingContext.DrawRectangle(Background, null, new Rect(0, 0, width, height));
            }

            // 横向边界对齐设备像素，1px 线在高 DPI 下不发虚（GuidelineSet 只接 double[]，不接 DoubleCollection）
            double lineY = Math.Round((height - LineWidth) / 2d);
            double hoverY = Math.Round((height - HoverWidth) / 2d);
            drawingContext.PushGuidelineSet(new GuidelineSet(
                null,
                new[] { 0d, lineY, lineY + LineWidth, hoverY + HoverWidth, height }));

            // 基础线画在槽中间：上（画布）下（图表）两块的分界就在这里
            if (LineBrush is Brush lineBrush)
            {
                drawingContext.DrawRectangle(lineBrush, null, new Rect(0, lineY, width, LineWidth));
            }

            double accentOpacity = AccentOpacity;
            if (accentOpacity > 0.004 && AccentBrush is Brush accentBrush)
            {
                var hoverBounds = new Rect(0, hoverY, width, HoverWidth);
                Brush? hoverBrush = CreateHoverBrush(LineBrush, accentBrush, _hoverRatio, width, accentOpacity);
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

            if (TargetElement == null)
            {
                return;
            }

            _window = Window.GetWindow(this);
            _dragOriginY = e.GetPosition(_window ?? (IInputElement)this).Y;
            _dragStartHeight = GetCurrentHeight();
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

            if (!_mouseDown || TargetElement == null || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            double currentY = e.GetPosition(_window ?? (IInputElement)this).Y;
            double deltaY = currentY - _dragOriginY;

            if (!_isDragging)
            {
                // 系统拖动阈值以内的抖动不算拖动，避免手抖就把面板拽歪
                if (Math.Abs(deltaY) < SystemParameters.MinimumVerticalDragDistance)
                {
                    return;
                }

                _isDragging = true;
                IsDragging = true;

                // 越过阈值后以当前位置为新原点、以当前可见高度为起点：整段位移都不丢
                _dragOriginY = currentY;
                _dragStartHeight = GetCurrentHeight();
            }

            // 向上拖（deltaY < 0）= 下方目标变高；折叠态按指针位移判恢复，故传入窗口坐标
            ApplyDragHeight(currentY);
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);

            // 折叠态不参与收尾钳制：拖回恢复已在 ApplyDragHeight 里越过阈值时处理
            if (_isDragging && !IsLeadingCollapsed && !IsTargetCollapsed)
            {
                // 拖动收尾钳制：把最终高度收回 [Min, Max]
                SetTargetHeight(GetCurrentHeight());
            }

            ResetGesture();
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);

            // 半途丢捕获（弹窗、Alt+Tab 等）必须复位，否则会卡在「按下」状态
            ResetGesture();
        }

        private static void OnTargetElementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not RowSplitterControl splitter || e.NewValue is not FrameworkElement target)
            {
                return;
            }

            // 绑定解析可能晚于首轮布局：目标就绪时立即把当前高度落到它上面，避免首帧用 XAML 里的默认尺寸。
            // 这里的钳制同时把上次记忆的折叠值（0 / 超出可用高度）收回到 [Min, Max]，即重开窗口不会停在折叠态。
            target.Height = splitter.ClampTargetHeight(splitter.TargetHeight);
        }

        private static void OnTargetHeightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is RowSplitterControl splitter)
            {
                splitter.ApplyTargetHeight();
            }
        }

        private static void OnHostElementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not RowSplitterControl splitter)
            {
                return;
            }

            if (e.OldValue is FrameworkElement oldHost)
            {
                oldHost.SizeChanged -= splitter.OnHostSizeChanged;
            }

            if (e.NewValue is FrameworkElement newHost)
            {
                newHost.SizeChanged += splitter.OnHostSizeChanged;
            }
        }

        /// <summary>
        /// 分区容器尺寸变化：折叠态跟着重算（铺满的新高度），未折叠时把超界高度收回可用范围，
        /// 避免窗口变矮后图表面板把画布挤到不可见。
        /// </summary>
        private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) => ReapplyForHostSize();

        private void ReapplyForHostSize()
        {
            double available = AvailableTargetHeight();
            if (IsLeadingCollapsed)
            {
                SetTargetHeightCore(available);
                return;
            }

            if (IsTargetCollapsed)
            {
                return;
            }

            double maxTarget = Math.Max(0d, available - Math.Max(MinLeadingHeight, 0d));
            if (TargetHeight > maxTarget)
            {
                SetTargetHeightCore(maxTarget);
            }
        }

        /// <summary>按鼠标横坐标换算高亮峰值位置，并请求重绘（阈值过滤，避免逐像素重绘）。</summary>
        private void UpdateHoverRatio(MouseEventArgs e)
        {
            double width = ActualWidth;
            if (width <= 0)
            {
                return;
            }

            double ratio = Math.Clamp(e.GetPosition(this).X / width, 0d, 1d);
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
        /// 构造悬浮高亮渐变：只在鼠标左右 <see cref="GlowRadius"/> 像素内从主色淡回分割线色，
        /// 其余部分保持分割线色（与基础线同一颜色，视觉上仍是同一条线）。
        /// 颜色 alpha 再乘 AccentOpacity，从而复用同一套画刷完成淡入淡出。
        /// </summary>
        private static Brush? CreateHoverBrush(Brush? lineBrush, Brush accentBrush, double peakRatio, double width, double opacity)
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

            double peakX = Math.Clamp(peakRatio, 0d, 1d) * width;
            double glow = Math.Min(GlowRadius, Math.Max(width / 2d, 1d));
            double shoulder = glow * 0.4d;
            Color shoulderColor = Blend(edgeColor, accentColor, 0.45d);

            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
            };
            gradient.GradientStops.Add(new GradientStop(edgeColor, Normalize(peakX - glow, width)));
            gradient.GradientStops.Add(new GradientStop(shoulderColor, Normalize(peakX - shoulder, width)));
            gradient.GradientStops.Add(new GradientStop(accentColor, Normalize(peakX, width)));
            gradient.GradientStops.Add(new GradientStop(shoulderColor, Normalize(peakX + shoulder, width)));
            gradient.GradientStops.Add(new GradientStop(edgeColor, Normalize(peakX + glow, width)));
            gradient.Freeze();
            return gradient;
        }

        /// <summary>像素位置换算成 0…1 的渐变偏移（越界钳制）。</summary>
        private static double Normalize(double offset, double width)
        {
            return Math.Clamp(offset / width, 0d, 1d);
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

        /// <summary>把高度钳到 [MinTargetHeight, MaxTargetHeight]（容忍配置反了的情况）。</summary>
        private double ClampTargetHeight(double height)
        {
            double min = Math.Max(MinTargetHeight, 0d);
            double max = Math.Max(min, MaxTargetHeight);
            return Math.Min(Math.Max(height, min), max);
        }

        /// <summary>取目标当前高度：拖动期间高度是本控件写的本地值，优先用它；缺失时退回实测高度。</summary>
        private double GetCurrentHeight()
        {
            FrameworkElement? target = TargetElement;
            if (target == null)
            {
                return ClampTargetHeight(TargetHeight);
            }

            return double.IsNaN(target.Height) ? target.ActualHeight : target.Height;
        }

        /// <summary>
        /// 拖动中的高度分配：折叠态先按「相对折叠点的位移」判恢复（拖回超过 CollapseDistance 即恢复），
        /// 常态再按 raw 落在区间/边界外多远决定钳制还是折叠。
        /// </summary>
        /// <param name="currentY">当前指针的窗口坐标 Y（折叠/恢复判定用）</param>
        private void ApplyDragHeight(double currentY)
        {
            double available = AvailableTargetHeight();
            double maxTarget = Math.Max(0d, available - Math.Max(MinLeadingHeight, 0d));

            // 窗口矮于「最小前导区 + 最小目标高」时以下限优先，先保证目标可见
            double lower = Math.Min(Math.Max(MinTargetHeight, 0d), maxTarget);
            double upper = Math.Max(lower, Math.Min(MaxTargetHeight, maxTarget));

            if (IsLeadingCollapsed)
            {
                if (currentY - _collapseAnchorY <= CollapseDistance)
                {
                    // 按住不动 / 继续向上：保持折叠（同一 raw 不再参与判定，故不会来回切）
                    SetTargetHeightCore(available);
                    return;
                }

                // 指针反向拖回超过阈值即恢复：换新基准，避免恢复瞬间又被同一 raw 判回折叠
                IsLeadingCollapsed = false;
                RebaseDrag(upper, currentY);
                SetTargetHeightCore(upper);
                return;
            }

            if (IsTargetCollapsed)
            {
                if (_collapseAnchorY - currentY <= CollapseDistance)
                {
                    // 按住不动 / 继续向下：保持折叠
                    SetTargetHeightCore(0d);
                    return;
                }

                IsTargetCollapsed = false;
                RebaseDrag(lower, currentY);
                SetTargetHeightCore(lower);
                return;
            }

            double raw = _dragStartHeight - (currentY - _dragOriginY);

            if (raw > maxTarget)
            {
                if (raw - maxTarget >= CollapseDistance)
                {
                    IsLeadingCollapsed = true;
                    IsTargetCollapsed = false;
                    _collapseAnchorY = currentY;
                    SetTargetHeightCore(available);
                    return;
                }

                SetTargetHeightCore(upper);
                return;
            }

            if (raw < lower)
            {
                if (lower - raw >= CollapseDistance)
                {
                    IsTargetCollapsed = true;
                    IsLeadingCollapsed = false;
                    _collapseAnchorY = currentY;
                    SetTargetHeightCore(0d);
                    return;
                }

                SetTargetHeightCore(lower);
                return;
            }

            SetTargetHeightCore(raw);
        }

        /// <summary>切换折叠/恢复后以当前指针为新原点、新高度为新基准，后续位移照常累计。</summary>
        private void RebaseDrag(double height, double currentY)
        {
            _dragStartHeight = height;
            _dragOriginY = currentY;
        }

        /// <summary>目标最多能有多高：分区容器可用高度减去前导区最小高度（无容器时退回上限）。</summary>
        private double AvailableTargetHeight()
        {
            if (HostElement is FrameworkElement host && host.ActualHeight > 0)
            {
                double thickness = double.IsNaN(Height) ? DefaultThickness : Height;
                return Math.Max(0d, host.ActualHeight - thickness);
            }

            return Math.Max(MinTargetHeight, MaxTargetHeight);
        }

        /// <summary>
        /// 写入目标高度：先更新自身的 <see cref="TargetHeight"/>（双向绑定回 VM），再落到目标元素。
        /// 用 SetCurrentValue 而非 SetValue：后者会把外部双向绑定整个替换掉。
        /// </summary>
        private void SetTargetHeight(double height) => SetTargetHeightCore(ClampTargetHeight(height));

        /// <summary>写值入口（折叠态写 0 或可用高度，不经过 [Min, Max] 钳制）。</summary>
        private void SetTargetHeightCore(double height)
        {
            double value = Math.Max(0d, height);
            if (Math.Abs(TargetHeight - value) < 0.01)
            {
                // 值没变也要补一次落地：外部刚改了 TargetElement 时 Height 可能还没跟上
                ApplyTargetHeight();
                return;
            }

            SetCurrentValue(TargetHeightProperty, value);
        }

        /// <summary>把 <see cref="TargetHeight"/> 落地到目标元素的 Height（折叠态不钳制，否则折叠写不进 0）。</summary>
        private void ApplyTargetHeight()
        {
            if (TargetElement is FrameworkElement target)
            {
                bool collapsed = IsLeadingCollapsed || IsTargetCollapsed;
                target.Height = Math.Max(0d, collapsed ? TargetHeight : ClampTargetHeight(TargetHeight));
            }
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
}
