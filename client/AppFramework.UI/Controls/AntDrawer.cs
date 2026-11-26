using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Core.Internationalization;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 抽屉通用关闭按钮的位置。默认右上：表头右侧留白正好放得下，
    /// 抽屉内容因此不必再各自在底部画一个「关闭」。
    /// </summary>
    public enum DrawerCloseButtonPlacement
    {
        /// <summary>不显示关闭按钮（内容区自己负责关闭，或只靠点遮罩）</summary>
        None,
        /// <summary>左上角</summary>
        TopLeft,
        /// <summary>右上角（默认）</summary>
        TopRight
    }

    /// <summary>
    /// 自研抽屉浮层：从某一边缘（<see cref="Dock"/>）滑入的「遮罩 + 面板」层，用于在无独立窗体的情况下
    /// 覆盖宿主内容呈现二级操作（如登录页「无密码用户选择」）。参考 HandyControl <c>Drawer</c> 的实现思路，
    /// 但去除 hc 依赖：改为直接借助宿主窗体的 <c>AdornerDecorator</c> 的 <see cref="AdornerLayer"/> 渲染浮层，
    /// 因而浮层不参与布局测量、不影响宿主窗体的 <c>SizeToContent</c>（这正是内联覆盖层在自动高度窗体里会顶高窗口的根因）。
    /// <para>用法：作为宿主内容 Grid 的子元素放置（自身零占位），内容放 <see cref="Content"/>（隐式属性），
    /// 绑定 <see cref="IsOpen"/>（双向）控制开合；面板内可用 <c>hc:ControlCommands.Close</c> 命令关闭抽屉。</para>
    /// </summary>
    [ContentProperty(nameof(Content))]
    public class AntDrawer : FrameworkElement
    {
        private DrawerAdorner? _adorner;
        private AdornerLayer? _layer;
        private Border? _mask;
        private ContentControl? _panel;
        private Grid? _contentHost;
        private TranslateTransform? _translate;
        private double _slideLength;
        private bool _isOpenVisual;

        static AntDrawer()
        {
            DataContextProperty.OverrideMetadata(typeof(AntDrawer),
                new FrameworkPropertyMetadata(DataContextPropertyChanged));
        }

        public AntDrawer()
        {
            // 窗体绑定可能在视觉树就绪前（Window.GetWindow 为 null）就把 IsOpen 置 true：Loaded 时补一次开合评估
            Loaded += (_, _) =>
            {
                if (IsOpen && !_isOpenVisual)
                {
                    Open();
                }
            };
        }

        #region 依赖属性 / 事件

        public static readonly RoutedEvent OpenedEvent = EventManager.RegisterRoutedEvent(
            nameof(Opened), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(AntDrawer));

        /// <summary>抽屉完全展开后触发。</summary>
        public event RoutedEventHandler Opened
        {
            add => AddHandler(OpenedEvent, value);
            remove => RemoveHandler(OpenedEvent, value);
        }

        public static readonly RoutedEvent ClosedEvent = EventManager.RegisterRoutedEvent(
            nameof(Closed), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(AntDrawer));

        /// <summary>抽屉完全收起后触发。</summary>
        public event RoutedEventHandler Closed
        {
            add => AddHandler(ClosedEvent, value);
            remove => RemoveHandler(ClosedEvent, value);
        }

        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
            nameof(IsOpen), typeof(bool), typeof(AntDrawer),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOpenChanged));

        /// <summary>是否展开。双向绑定宿主 VM 的状态位。</summary>
        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        public static readonly DependencyProperty DockProperty = DependencyProperty.Register(
            nameof(Dock), typeof(Dock), typeof(AntDrawer), new PropertyMetadata(Dock.Right));

        /// <summary>面板停靠/滑入的边缘（默认右侧）。</summary>
        public Dock Dock
        {
            get => (Dock)GetValue(DockProperty);
            set => SetValue(DockProperty, value);
        }

        public static readonly DependencyProperty ShowMaskProperty = DependencyProperty.Register(
            nameof(ShowMask), typeof(bool), typeof(AntDrawer), new PropertyMetadata(true));

        /// <summary>是否显示半透明遮罩。</summary>
        public bool ShowMask
        {
            get => (bool)GetValue(ShowMaskProperty);
            set => SetValue(ShowMaskProperty, value);
        }

        public static readonly DependencyProperty MaskCanCloseProperty = DependencyProperty.Register(
            nameof(MaskCanClose), typeof(bool), typeof(AntDrawer), new PropertyMetadata(true));

        /// <summary>点击遮罩是否关闭抽屉。</summary>
        public bool MaskCanClose
        {
            get => (bool)GetValue(MaskCanCloseProperty);
            set => SetValue(MaskCanCloseProperty, value);
        }

        public static readonly DependencyProperty MaskBrushProperty = DependencyProperty.Register(
            nameof(MaskBrush), typeof(Brush), typeof(AntDrawer), new PropertyMetadata(null));

        /// <summary>遮罩画刷；为空时回退为半透明黑。</summary>
        public Brush? MaskBrush
        {
            get => (Brush?)GetValue(MaskBrushProperty);
            set => SetValue(MaskBrushProperty, value);
        }

        public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(
            nameof(Content), typeof(object), typeof(AntDrawer), new PropertyMetadata(null));

        /// <summary>抽屉面板内容（隐式属性，直接在 XAML 里内联书写）。</summary>
        public object? Content
        {
            get => GetValue(ContentProperty);
            set => SetValue(ContentProperty, value);
        }

        public static readonly DependencyProperty CloseButtonPlacementProperty = DependencyProperty.Register(
            nameof(CloseButtonPlacement), typeof(DrawerCloseButtonPlacement), typeof(AntDrawer),
            new PropertyMetadata(DrawerCloseButtonPlacement.TopRight, OnCloseButtonPlacementChanged));

        /// <summary>
        /// 通用关闭按钮位置（默认右上）。按钮只画图标、叠在面板角上，不占内容行高，
        /// 因此各业务抽屉不必再在底部放一个「关闭」按钮。
        /// </summary>
        public DrawerCloseButtonPlacement CloseButtonPlacement
        {
            get => (DrawerCloseButtonPlacement)GetValue(CloseButtonPlacementProperty);
            set => SetValue(CloseButtonPlacementProperty, value);
        }

        #endregion

        private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((AntDrawer)d).UpdateOpenState((bool)e.NewValue);

        private static void OnCloseButtonPlacementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((AntDrawer)d).ApplyCloseButtonPlacement();

        private static void DataContextPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((AntDrawer)d)._panel?.SetValue(DataContextProperty, e.NewValue);

        private void UpdateOpenState(bool isOpen)
        {
            if (Content is null || DesignerProperties.GetIsInDesignMode(this))
            {
                return;
            }

            if (isOpen)
            {
                Open();
            }
            else if (_isOpenVisual)
            {
                Close();
            }
        }

        /// <summary>定位宿主窗体模板里的 AdornerDecorator，取其 AdornerLayer 与被装饰的内容元素。</summary>
        private bool TryResolveLayer(out AdornerLayer? layer, out UIElement? adorned)
        {
            layer = null;
            adorned = null;

            var window = Window.GetWindow(this);
            if (window is null)
            {
                return false;
            }

            var decorator = FindAdornerDecorator(window);
            if (decorator?.AdornerLayer is null || decorator.Child is null)
            {
                return false;
            }

            layer = decorator.AdornerLayer;
            adorned = decorator.Child;
            return true;
        }

        private static AdornerDecorator? FindAdornerDecorator(DependencyObject root)
        {
            if (root is AdornerDecorator decorator)
            {
                return decorator;
            }

            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var found = FindAdornerDecorator(VisualTreeHelper.GetChild(root, i));
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private void Open()
        {
            if (!TryResolveLayer(out var layer, out var adorned) || adorned is null)
            {
                return;
            }

            // 上一次浮层若还在（收起动画没跑完就又点开），先按旧 layer 摘干净再重建，
            // 否则同一份业务内容会被挂到两个宿主上
            DetachOverlay();
            _layer = layer;
            BuildOverlay(adorned);
            if (_adorner is null)
            {
                return;
            }

            _isOpenVisual = true;
            _layer.Remove(_adorner);
            _layer.Add(_adorner);

            var storyboard = new Storyboard();
            if (_mask is not null && MotionManager.ShouldAnimate)
            {
                storyboard.Children.Add(Fade(_mask, 1));
            }
            else if (_mask is not null)
            {
                _mask.Opacity = 1;
            }

            if (_translate is not null)
            {
                var slide = new DoubleAnimation(0, MotionManager.ShouldAnimate ? MotionManager.SlowDuration : TimeSpan.Zero)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                Storyboard.SetTarget(slide, _panel!);
                Storyboard.SetTargetProperty(slide, new PropertyPath(_propertyName));
                storyboard.Children.Add(slide);
            }

            if (MotionManager.ShouldAnimate)
            {
                storyboard.Completed += (_, _) => RaiseEvent(new RoutedEventArgs(OpenedEvent, this));
                storyboard.Begin();
            }
            else
            {
                RaiseEvent(new RoutedEventArgs(OpenedEvent, this));
            }
        }

        private void Close()
        {
            // 收起动画跑完前若又被打开（IsOpen 置回 true），这一次收起的收尾必须作废：
            // 否则 Completed 会摘掉新浮层、清空新内容，抽屉表现为「开着却空白」
            DrawerAdorner? closingAdorner = _adorner;

            var storyboard = new Storyboard();
            if (_mask is not null && MotionManager.ShouldAnimate)
            {
                storyboard.Children.Add(Fade(_mask, 0));
            }

            if (_translate is not null)
            {
                var slide = new DoubleAnimation(_slideLength, MotionManager.ShouldAnimate ? MotionManager.SlowDuration : TimeSpan.Zero)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                };
                Storyboard.SetTarget(slide, _panel!);
                Storyboard.SetTargetProperty(slide, new PropertyPath(_propertyName));
                storyboard.Children.Add(slide);
            }

            void Finish()
            {
                if (!ReferenceEquals(_adorner, closingAdorner))
                {
                    return; // 已被重新打开：新的浮层接手，这里不要再动它
                }

                _isOpenVisual = false;
                DetachOverlay();
                RaiseEvent(new RoutedEventArgs(ClosedEvent, this));
            }

            if (MotionManager.ShouldAnimate)
            {
                storyboard.Completed += (_, _) => Finish();
                storyboard.Begin();
            }
            else
            {
                Finish();
            }
        }

        private string _propertyName = "(UIElement.RenderTransform).(TranslateTransform.X)";

        private void BuildOverlay(UIElement adorned)
        {
            // 复算被装饰元素尺寸（面板据此贴合某一边并计算滑入距离）
            var host = new Grid
            {
                ClipToBounds = true,
            };

            if (ShowMask)
            {
                _mask = new Border
                {
                    Background = MaskBrush ?? new SolidColorBrush(Color.FromArgb(0x88, 0x00, 0x00, 0x00)),
                    Opacity = 0,
                };
                _mask.PreviewMouseLeftButtonDown += OnMaskMouseDown;
                host.Children.Add(_mask);
            }
            else
            {
                _mask = null;
            }

            _translate = new TranslateTransform();
            _panel = new ContentControl
            {
                Content = BuildPanelContent(Content),
                RenderTransform = _translate,
                DataContext = DataContext,
            };
            // 面板内可用 hc:ControlCommands.Close 关闭（与登录页内容里的返回按钮约定一致）
            _panel.CommandBindings.Add(new CommandBinding(HandyControl.Interactivity.ControlCommands.Close,
                (_, _) => SetCurrentValue(IsOpenProperty, false)));

            // 以内容理想尺寸决定滑入距离（与 hc Drawer 一致：先量 DesiredSize 再按 Dock 平移）
            _panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = _panel.DesiredSize;
            switch (Dock)
            {
                case Dock.Left:
                    _panel.HorizontalAlignment = HorizontalAlignment.Left;
                    _panel.VerticalAlignment = VerticalAlignment.Stretch;
                    _translate.X = -size.Width;
                    _slideLength = -size.Width;
                    _propertyName = "(UIElement.RenderTransform).(TranslateTransform.X)";
                    break;
                case Dock.Top:
                    _panel.HorizontalAlignment = HorizontalAlignment.Stretch;
                    _panel.VerticalAlignment = VerticalAlignment.Top;
                    _translate.Y = -size.Height;
                    _slideLength = -size.Height;
                    _propertyName = "(UIElement.RenderTransform).(TranslateTransform.Y)";
                    break;
                case Dock.Bottom:
                    _panel.HorizontalAlignment = HorizontalAlignment.Stretch;
                    _panel.VerticalAlignment = VerticalAlignment.Bottom;
                    _translate.Y = size.Height;
                    _slideLength = size.Height;
                    _propertyName = "(UIElement.RenderTransform).(TranslateTransform.Y)";
                    break;
                case Dock.Right:
                default:
                    _panel.HorizontalAlignment = HorizontalAlignment.Right;
                    _panel.VerticalAlignment = VerticalAlignment.Stretch;
                    _translate.X = size.Width;
                    _slideLength = size.Width;
                    _propertyName = "(UIElement.RenderTransform).(TranslateTransform.X)";
                    break;
            }

            host.Children.Add(_panel);
            _adorner = new DrawerAdorner(adorned, host);
        }

        /// <summary>
        /// 摘掉浮层并断开浮层与业务内容的逻辑父子关系。
        /// 只把 adorner 从 layer 上摘掉是不够的：面板 → 角标宿主 Grid → 业务内容 两级逻辑父子还挂着，
        /// 下次 Open 重建浮层时会把同一份业务内容再挂到新宿主上，直接抛
        /// 「指定的元素已经是另一个元素的逻辑子元素。请先将其断开连接。」
        /// （现场复现：批量导出执行中关掉抽屉，再点开必炸）。
        /// </summary>
        private void DetachOverlay()
        {
            if (_adorner is not null && _layer is not null)
            {
                _layer.Remove(_adorner);
            }

            // 先清宿主 Grid 的子元素（业务内容 + 角标按钮），再清面板内容（宿主 Grid 本身）：
            // 两级都要断，只断其中一级下次重建照样重父失败
            _contentHost?.Children.Clear();
            _contentHost = null;
            _closeButton = null;
            if (_panel is not null)
            {
                _panel.Content = null;
            }

            _panel = null;
            _adorner = null;
            _mask = null;
            _translate = null;
        }

        private void OnMaskMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (MaskCanClose)
            {
                SetCurrentValue(IsOpenProperty, false);
            }
        }

        #region 通用关闭按钮

        /// <summary>关闭图标码位（与工具条 / 导出抽屉的关闭按钮同一字形）</summary>
        private const string CloseGlyph = "\ue68c";

        private FrameworkElement? _closeButton;

        /// <summary>
        /// 把关闭按钮叠在面板角上：外层 Grid 不影响调用方内容的尺寸与对齐，
        /// 按钮只占自己那一角（默认右上，与 Ant Design Drawer 一致）。
        /// </summary>
        private object? BuildPanelContent(object? content)
        {
            _closeButton = null;
            if (content is null || DesignerProperties.GetIsInDesignMode(this))
            {
                return content;
            }

            if (CloseButtonPlacement == DrawerCloseButtonPlacement.None)
            {
                return content;
            }

            _closeButton = CreateCloseButton();
            Grid host = new();
            host.Children.Add(content as UIElement ?? new ContentControl { Content = content });
            host.Children.Add(_closeButton);
            _contentHost = host; // 收起时按它把业务内容摘回来（否则重开会重父失败）
            ApplyCloseButtonPlacement();
            return host;
        }

        /// <summary>
        /// 只画一个图标的关闭按钮：字号/尺寸跟随正文字号挡位（字体放大到 200% 时不会变成小点），
        /// 底色只在悬停时给一块次要底色，常态与面板同色，因此不会与内容区标题争视觉重心。
        /// </summary>
        private FrameworkElement CreateCloseButton()
        {
            double body = FontSizeManager.Instance.BodyFontSize;
            TextBlock glyph = new()
            {
                Text = CloseGlyph,
                FontSize = Math.Max(12, body * 0.7),
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");

            double side = Math.Max(24, body * 1.4);
            Border button = new()
            {
                Width = side,
                Height = side,
                CornerRadius = new CornerRadius(4),
                Child = glyph,
                Cursor = Cursors.Hand,
                ToolTip = LanguageManager.Instance["ADC_Close"],
            };
            // 悬停才上底色：常态不给本地值（Background 为 null 即透明），移开后 ClearValue 又能跟上主题
            button.MouseEnter += (_, _) => button.SetResourceReference(Border.BackgroundProperty, "SecondaryRegionBrush");
            button.MouseLeave += (_, _) => button.ClearValue(Border.BackgroundProperty);
            button.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SetCurrentValue(IsOpenProperty, false);
            };
            return button;
        }

        /// <summary>按 <see cref="CloseButtonPlacement"/> 摆位；抽屉已展开时改属性也立即生效。</summary>
        private void ApplyCloseButtonPlacement()
        {
            if (_closeButton is null)
            {
                return;
            }

            bool hidden = CloseButtonPlacement == DrawerCloseButtonPlacement.None;
            bool left = CloseButtonPlacement == DrawerCloseButtonPlacement.TopLeft;
            _closeButton.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            _closeButton.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _closeButton.VerticalAlignment = VerticalAlignment.Top;
            _closeButton.Margin = left ? new Thickness(4, 4, 0, 0) : new Thickness(0, 4, 4, 0);
        }

        #endregion

        private static DoubleAnimation Fade(UIElement target, double to)
        {
            var anim = new DoubleAnimation(to, MotionManager.SlowDuration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(anim, target);
            Storyboard.SetTargetProperty(anim, new PropertyPath(UIElement.OpacityProperty));
            return anim;
        }

        /// <summary>单可视子元素的 Adorner：把浮层 host 铺满被装饰元素（内容区）尺寸。</summary>
        private sealed class DrawerAdorner : Adorner
        {
            private readonly UIElement _child;

            public DrawerAdorner(UIElement adornedElement, UIElement child) : base(adornedElement)
            {
                _child = child;
                AddVisualChild(child);
                // 让浮层沿用被装饰元素的逻辑树上下文（命令路由、绑定等）
                AddLogicalChild(child);
            }

            protected override int VisualChildrenCount => 1;

            protected override Size MeasureOverride(Size constraint)
            {
                _child.Measure(constraint);
                return AdornedElement.RenderSize;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                _child.Arrange(new Rect(finalSize));
                return finalSize;
            }

            protected override Visual GetVisualChild(int index) => _child;
        }
    }
}
