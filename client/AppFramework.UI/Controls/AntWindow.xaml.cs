using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 自研统一弹窗窗体基类：与主窗体（hc:Window）同源的非透明系统窗——保留 WPF 默认 WindowStyle（单边框）且 <c>AllowsTransparency=false</c>。
    /// 外观统一为直角 + 1px 窄描边（BorderBrush），阴影/开合/最小化/最大化过渡全部由 DWM 承接：
    /// 不再自绘 20px 透明余量、大圆角与整窗外发光——透明分层窗的整窗合成与 DropShadow 逐帧重算是拖拽/最大化卡顿的来源。
    /// 1px 描边以覆盖层绘制，不参与布局与命中，标题行 29 高（与主窗体一致）、内容从 29 起，WindowChrome 几何无需为描边补偿；
    /// 最大化时模板把内容根内缩 8（客户区会被 WindowChrome 按窗口边框外扩一圈），caption 同步取 37 覆盖整条标题行。
    /// 标题栏功能齐全（拖动移动 / 双击最大化还原 / 置顶 / 最小化 / 最大化还原 / 关闭），视觉令牌见 Themes/Controls/AntWindow.xaml。
    /// </summary>
    [TemplatePart(Name = PartTitleBar, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PartMinimize, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PartMaxRestore, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PartClose, Type = typeof(ButtonBase))]
    public class AntWindow : Window
    {
        private const string PartTitleBar = "PART_TitleBar";
        private const string PartMinimize = "PART_Minimize";
        private const string PartMaxRestore = "PART_MaxRestore";
        private const string PartClose = "PART_Close";

        static AntWindow()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(AntWindow),
                new FrameworkPropertyMetadata(typeof(AntWindow)));
            // 保持默认 WindowStyle（SingleBorderWindow）+ 非透明：与主窗体 hc:Window 走同一条 DWM 路径，
            // 系统负责窗口阴影与开合/最大化过渡；WindowStyle=None 的分层窗拿不到这些系统动效。
        }

        public AntWindow()
        {
            // 关键：本库无 generic.xaml / ThemeInfo，样式以隐式（键=typeof(AntWindow)）形式挂在 App.Resources。
            // 隐式样式按元素“精确类型”匹配，而各弹窗都是 AntWindow 的派生类（精确类型=派生类），
            // 加上 DefaultStyleKey 的主题查找读不到 App.Resources，导致派生窗体拿不到 Template→内容不呈现、整窗透明。
            // 显式把该样式以资源引用方式挂到每个实例（含派生类），即可命中 Template；派生窗体若自设 Style 仍以本地值优先。
            SetResourceReference(StyleProperty, typeof(AntWindow));
            WindowWorkAreaFitter.Attach(this);
        }

        #region 附加属性

        /// <summary>标题栏自定义扩展内容（宿主往右侧按钮组前方插入的业务按钮，如主题/语言/置顶），对齐旧 hc:Window.NonClientAreaContent 语义。</summary>
        public static readonly DependencyProperty TitleBarExtrasProperty =
            DependencyProperty.Register(nameof(TitleBarExtras), typeof(object), typeof(AntWindow), new PropertyMetadata(null));

        public object? TitleBarExtras
        {
            get => GetValue(TitleBarExtrasProperty);
            set => SetValue(TitleBarExtrasProperty, value);
        }

        /// <summary>是否显示标题文本（默认显示，取 <see cref="Window.Title"/>）。</summary>
        public static readonly DependencyProperty ShowTitleProperty =
            DependencyProperty.Register(nameof(ShowTitle), typeof(bool), typeof(AntWindow), new PropertyMetadata(true));

        public bool ShowTitle
        {
            get => (bool)GetValue(ShowTitleProperty);
            set => SetValue(ShowTitleProperty, value);
        }

        /// <summary>是否显示置顶按钮（默认显示）。</summary>
        public static readonly DependencyProperty ShowPinProperty =
            DependencyProperty.Register(nameof(ShowPin), typeof(bool), typeof(AntWindow), new PropertyMetadata(true));

        public bool ShowPin
        {
            get => (bool)GetValue(ShowPinProperty);
            set => SetValue(ShowPinProperty, value);
        }

        #endregion

        /// <summary>置顶状态供模板内 ToggleButton 双向绑定（直接绑 Window.Topmost 亦可，此项仅为语义显式化）。</summary>
        public static readonly DependencyProperty IsPinnedProperty =
            DependencyProperty.Register(nameof(IsPinned), typeof(bool), typeof(AntWindow),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public bool IsPinned
        {
            get => (bool)GetValue(IsPinnedProperty);
            set => SetValue(IsPinnedProperty, value);
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            if (GetTemplateChild(PartMinimize) is ButtonBase min)
            {
                min.Click -= OnMinimizeClick;
                min.Click += OnMinimizeClick;
            }
            if (GetTemplateChild(PartMaxRestore) is ButtonBase max)
            {
                max.Click -= OnMaxRestoreClick;
                max.Click += OnMaxRestoreClick;
            }
            if (GetTemplateChild(PartClose) is ButtonBase close)
            {
                close.Click -= OnCloseClick;
                close.Click += OnCloseClick;
            }
            if (GetTemplateChild(PartTitleBar) is UIElement bar)
            {
                bar.MouseLeftButtonDown -= OnTitleBarMouseDown;
                bar.MouseLeftButtonDown += OnTitleBarMouseDown;
            }
        }

        private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnMaxRestoreClick(object sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

        /// <summary>
        /// 标题栏拖动：单击拖动移动（最大化态先还原再随鼠标移动，贴近系统行为），双击切换最大化/还原。
        /// 命中按钮（IsHitTestVisibleInChrome 区域）时事件已被消费，不会走到这里；这里再对按钮类源做一次兜底跳过。
        /// </summary>
        private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
            {
                return;
            }

            // 双击：可最大化时才切换
            if (e.ClickCount == 2)
            {
                if (ResizeMode == ResizeMode.CanResize || ResizeMode == ResizeMode.CanResizeWithGrip)
                {
                    OnMaxRestoreClick(sender, e);
                }
                return;
            }

            // 起点若落在按钮上（继承命中失败时的兜底）不启动拖拽
            if (e.OriginalSource is DependencyObject source && IsWithinInteractiveControl(source))
            {
                return;
            }

            try
            {
                if (WindowState == WindowState.Maximized)
                {
                    // 最大化拖动：还原并让窗口“跟随”鼠标（把光标位置换算到还原窗的相对位置）
                    var point = PointToScreen(e.GetPosition(this));
                    WindowState = WindowState.Normal;
                    Left = point.X - ActualWidth / 2;
                    Top = point.Y - SystemParameters.WindowCaptionHeight;
                }
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // DragMove 仅在左键按下态有效；极端竞态下鼠标已抬起则忽略
            }
        }

        private static bool IsWithinInteractiveControl(DependencyObject source)
        {
            while (source is not null && source is not Window)
            {
                if (source is ButtonBase or ToggleButton or CheckBox or Hyperlink)
                {
                    return true;
                }
                source = VisualTreeHelper.GetParent(source);
            }
            return false;
        }

        #region 最大化贴合工作区（窗口矩形夹取 + 客户区外扩补偿）

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            // 系统窗的开合/最大化过渡由 DWM 负责，这里挂 WM_GETMINMAXINFO 钩子做工作区夹取与最小尺寸回填；
            // 客户区在最大化时按窗口边框外扩的那 8 DIP 由模板内缩补偿（见 Themes/Controls/AntWindow.xaml）。
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                source.AddHook(WndProc);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // WM_GETMINMAXINFO：按当前显示器工作区夹取最大化位置与尺寸（含任务栏自动隐藏时的兜底）：
            // 窗口矩形贴住工作区，模板再内缩 8 后可见内容与工作区完全重合。
            const int WM_GETMINMAXINFO = 0x0024;
            if (msg == WM_GETMINMAXINFO)
            {
                WmGetMinMaxInfo(hwnd, lParam);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
        {
            MINMAXINFO mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);

            // 最小尺寸：本 hook 对 WM_GETMINMAXINFO 置 handled=true，WPF 默认按 MinWidth/MinHeight 回填 ptMinTrackSize 的逻辑不会执行，
            // 拖拽缩放的最小限制必须在此显式写回。MinWidth/MinHeight 是 DIP，MINMAXINFO 用物理像素（窗口外框即内容区，无透明余量）。
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            if (MinWidth > 0)
            {
                mmi.ptMinTrackSize.X = Math.Max(mmi.ptMinTrackSize.X, (int)Math.Ceiling(MinWidth * dpi.DpiScaleX));
            }
            if (MinHeight > 0)
            {
                mmi.ptMinTrackSize.Y = Math.Max(mmi.ptMinTrackSize.Y, (int)Math.Ceiling(MinHeight * dpi.DpiScaleY));
            }

            const int MONITOR_DEFAULTTONEAREST = 0x00000002;
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
                GetMonitorInfo(monitor, ref monitorInfo);
                RECT work = monitorInfo.rcWork;
                RECT monitorRect = monitorInfo.rcMonitor;

                mmi.ptMaxPosition.X = Math.Abs(work.Left - monitorRect.Left);
                mmi.ptMaxPosition.Y = Math.Abs(work.Top - monitorRect.Top);
                mmi.ptMaxSize.X = Math.Abs(work.Right - work.Left);
                mmi.ptMaxSize.Y = Math.Abs(work.Bottom - work.Top);
            }

            Marshal.StructureToPtr(mmi, lParam, true);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        #endregion
    }
}
