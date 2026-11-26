using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Themes;
using ScottPlot;
using ScottPlot.Plottables;
using MediaBrush = System.Windows.Media.SolidColorBrush;
using MediaColor = System.Windows.Media.Color;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// <see cref="ScottPlot"/> 图表封装控件。
    /// <para>功能：右键菜单汉化（语言切换自动重建）、十字光标最近点提示、
    /// 节流渲染（高频数据更新时避免全量重绘）、线程安全的曲线/标注管理 API。</para>
    /// <para>所有公共数据 API 可在任意线程调用，内部统一调度到 UI 线程执行。</para>
    /// </summary>
    public partial class ScottPlotChartControl : UserControl
    {
        private sealed class CurveEntry
        {
            public required Scatter Scatter { get; init; }

            public required double[] Xs { get; init; }

            public required double[] Ys { get; init; }
        }

        private sealed class MarkerEntry
        {
            public required Marker Marker { get; init; }

            public required Text Label { get; init; }
        }

        private sealed class LineEntry
        {
            public required IPlottable Plottable { get; init; }
        }

        private sealed class SpanEntry
        {
            public required IPlottable Span { get; init; }
        }

        private readonly Dictionary<string, CurveEntry> _curves = new();
        private readonly Dictionary<string, MarkerEntry> _markers = new();
        private readonly Dictionary<string, LineEntry> _lines = new();
        private readonly Dictionary<string, SpanEntry> _spans = new();
        private readonly Crosshair _crosshair;
        private readonly Text _tooltip;
        private readonly DispatcherTimer _renderTimer;
        private readonly AntPlotMenu _plotMenu;
        private bool _dirty;
        private bool _gridVisible = true;
        private bool _legendVisible = true;
        private bool _languageHooked;
        private bool _themeHooked;
        private bool _autoFollowZoom;
        private bool _showNearestPoint = true;
        private bool _gridDashed = true;

        /// <summary>鼠标命中判定半径（像素）</summary>
        private const float NearestMaxDistance = 15f;

        /// <summary>图表字体名（必须带 " UI" 后缀：实测 ScottPlot 对 "Microsoft YaHei" 匹配失败会回退 Segoe UI，不含中文字形导致乱码）</summary>
        private const string ChartFontName = "Microsoft YaHei UI";

        static ScottPlotChartControl()
        {
            // 全局默认字体：ScottPlot 默认字体不含中文字形，会导致坐标轴/图例/标注乱码
            ScottPlot.Fonts.Default = ChartFontName;

            DefaultStyleKeyProperty.OverrideMetadata(typeof(ScottPlotChartControl),
                new FrameworkPropertyMetadata(typeof(UserControl)));
        }

        public ScottPlotChartControl()
        {
            InitializeComponent();

            // 右键菜单换成自绘实现：开关项做成真正的勾选项（勾号画在左侧图标列），
            // 不再用 “✓ ” 文字前缀（那会把勾选项的文字整体右移，与普通项对不齐）。
            _plotMenu = new AntPlotMenu(PlotView);
            PlotView.Menu = _plotMenu;

            // 十字光标：常驻但默认隐藏，命中最近点时显示
            _crosshair = PlotView.Plot.Add.Crosshair(0, 0);
            _crosshair.IsVisible = false;
            _crosshair.LineColor = Color.FromHex("#888888");
            _crosshair.LineWidth = 1;

            // 最近点数值提示框
            _tooltip = PlotView.Plot.Add.Text(string.Empty, 0, 0);
            _tooltip.IsVisible = false;
            _tooltip.OffsetX = 12;
            _tooltip.OffsetY = -18;
            _tooltip.LabelStyle.ForeColor = Color.FromHex("#FFFFFF");
            _tooltip.LabelStyle.BackgroundColor = Color.FromHex("#504958E5");   // ScottPlot 十六进制为 RRGGBBAA 顺序（此处 90% 不透明度背景）
            _tooltip.LabelStyle.BorderColor = Color.FromHex("#504958");
            _tooltip.LabelStyle.BorderWidth = 1;
            _tooltip.LabelStyle.Padding = 6;

            // 默认显示图例（有曲线标签时自动渲染）
            PlotView.Plot.ShowLegend();

            // 默认虚线网格
            ApplyGridPattern();

            // 统一应用图表字体（中文字体 + 默认字号）
            ApplyChartFonts();

            // 按当前主题应用图表配色（背景/轴/网格/图例）
            ApplyChartTheme();

            // 节流渲染定时器：QueueRender 只标脏，tick 统一刷新
            _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(RenderIntervalMs),
            };
            _renderTimer.Tick += OnRenderTimerTick;

            PlotView.MouseMove += OnPlotMouseMove;
            PlotView.MouseLeave += OnPlotMouseLeave;
            AddHandler(ContextMenuOpeningEvent, new ContextMenuEventHandler(OnContextMenuOpening), true);

            // 滚轮在本控件上用于图表缩放：吞掉冒泡的 MouseWheel，避免外层 ScrollViewer（节点编辑/预览面板）跟随滚动。
            // handledEventsToo=true 保证即便子级 WpfPlot 已在内部处理缩放，仍由本控件收尾置 Handled。
            AddHandler(MouseWheelEvent, new MouseWheelEventHandler(OnChartMouseWheel), handledEventsToo: true);

            Loaded += OnControlLoaded;
            Unloaded += OnControlUnloaded;
        }

        private void OnChartMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // 缩放已由子级 WpfPlot 处理；阻止事件继续冒泡到外层滚动容器。
            e.Handled = true;
        }

        #region 依赖属性

        /// <summary>是否启用右键菜单（false 时菜单清空且拦截弹出）</summary>
        public static readonly DependencyProperty EnableContextMenuProperty = DependencyProperty.Register(
            nameof(EnableContextMenu), typeof(bool), typeof(ScottPlotChartControl),
            new PropertyMetadata(true, OnEnableContextMenuChanged));

        public bool EnableContextMenu
        {
            get => (bool)GetValue(EnableContextMenuProperty);
            set => SetValue(EnableContextMenuProperty, value);
        }

        private static void OnEnableContextMenuChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ScottPlotChartControl control)
            {
                return;
            }

            if ((bool)e.NewValue)
            {
                control.RebuildContextMenu();
            }
            else
            {
                control._plotMenu.Clear();
            }
        }

        /// <summary>是否启用十字光标与最近点提示</summary>
        public static readonly DependencyProperty EnableCrosshairProperty = DependencyProperty.Register(
            nameof(EnableCrosshair), typeof(bool), typeof(ScottPlotChartControl),
            new PropertyMetadata(true, OnEnableCrosshairChanged));

        public bool EnableCrosshair
        {
            get => (bool)GetValue(EnableCrosshairProperty);
            set => SetValue(EnableCrosshairProperty, value);
        }

        private static void OnEnableCrosshairChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ScottPlotChartControl { PlotView: not null } control && !(bool)e.NewValue)
            {
                control.HideCrosshair();
            }
        }

        /// <summary>自动跟随曲线缩放（true 时：有曲线数据自动适配数据范围；无曲线数据时显示默认范围 DefaultXMin~DefaultXMax / DefaultYMin~DefaultYMax）</summary>
        public static readonly DependencyProperty AutoFollowZoomProperty = DependencyProperty.Register(
            nameof(AutoFollowZoom), typeof(bool), typeof(ScottPlotChartControl),
            new PropertyMetadata(false, OnAutoFollowZoomChanged));

        public bool AutoFollowZoom
        {
            get => (bool)GetValue(AutoFollowZoomProperty);
            set => SetValue(AutoFollowZoomProperty, value);
        }

        private static void OnAutoFollowZoomChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ScottPlotChartControl { PlotView: not null } control)
            {
                return;
            }

            control._autoFollowZoom = (bool)e.NewValue;
            if (control._autoFollowZoom)
            {
                control.ApplyAutoFollowZoom();
            }

            control.QueueRender();
        }

        /// <summary>默认 X 轴最小值（自动跟随开启且无曲线数据时显示的默认范围；缺省 0）</summary>
        public static readonly DependencyProperty DefaultXMinProperty = DependencyProperty.Register(
            nameof(DefaultXMin), typeof(double), typeof(ScottPlotChartControl),
            new PropertyMetadata(0d, OnDefaultLimitsChanged));

        public double DefaultXMin
        {
            get => (double)GetValue(DefaultXMinProperty);
            set => SetValue(DefaultXMinProperty, value);
        }

        /// <summary>默认 X 轴最大值（缺省 10）</summary>
        public static readonly DependencyProperty DefaultXMaxProperty = DependencyProperty.Register(
            nameof(DefaultXMax), typeof(double), typeof(ScottPlotChartControl),
            new PropertyMetadata(10d, OnDefaultLimitsChanged));

        public double DefaultXMax
        {
            get => (double)GetValue(DefaultXMaxProperty);
            set => SetValue(DefaultXMaxProperty, value);
        }

        /// <summary>默认 Y 轴最小值（缺省 0）</summary>
        public static readonly DependencyProperty DefaultYMinProperty = DependencyProperty.Register(
            nameof(DefaultYMin), typeof(double), typeof(ScottPlotChartControl),
            new PropertyMetadata(0d, OnDefaultLimitsChanged));

        public double DefaultYMin
        {
            get => (double)GetValue(DefaultYMinProperty);
            set => SetValue(DefaultYMinProperty, value);
        }

        /// <summary>默认 Y 轴最大值（缺省 10）</summary>
        public static readonly DependencyProperty DefaultYMaxProperty = DependencyProperty.Register(
            nameof(DefaultYMax), typeof(double), typeof(ScottPlotChartControl),
            new PropertyMetadata(10d, OnDefaultLimitsChanged));

        public double DefaultYMax
        {
            get => (double)GetValue(DefaultYMaxProperty);
            set => SetValue(DefaultYMaxProperty, value);
        }

        private static void OnDefaultLimitsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ScottPlotChartControl control)
            {
                control.QueueRender();
            }
        }

        /// <summary>图表字体大小（应用于刻度标签、轴标题、总标题、图例、标注与提示文本；缺省 16，ScottPlot 默认 12 偏小）</summary>
        public static readonly DependencyProperty ChartFontSizeProperty = DependencyProperty.Register(
            nameof(ChartFontSize), typeof(double), typeof(ScottPlotChartControl),
            new PropertyMetadata(16d, OnChartFontSizeChanged, CoerceChartFontSize));

        public double ChartFontSize
        {
            get => (double)GetValue(ChartFontSizeProperty);
            set => SetValue(ChartFontSizeProperty, value);
        }

        /// <summary>字体大小约束在 6~72（非法输入回退缺省 16）</summary>
        private static object CoerceChartFontSize(DependencyObject d, object baseValue)
        {
            double value = (double)baseValue;
            return double.IsFinite(value) ? Math.Clamp(value, 6d, 72d) : 16d;
        }

        private static void OnChartFontSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ScottPlotChartControl { PlotView: not null } control)
            {
                control.ApplyChartFonts();
                control.QueueRender();
            }
        }

        /// <summary>图表总标题（空 = 不显示）</summary>
        public static readonly DependencyProperty ChartTitleProperty = DependencyProperty.Register(
            nameof(ChartTitle), typeof(string), typeof(ScottPlotChartControl),
            new PropertyMetadata(string.Empty, OnChartTitleChanged));

        public string ChartTitle
        {
            get => (string)GetValue(ChartTitleProperty);
            set => SetValue(ChartTitleProperty, value);
        }

        private static void OnChartTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ScottPlotChartControl { PlotView: not null } control)
            {
                return;
            }

            string text = e.NewValue as string ?? string.Empty;
            control.PlotView.Plot.Axes.Title.Label.Text = text;
            control.PlotView.Plot.Axes.Title.IsVisible = text.Length > 0;
            control.QueueRender();
        }

        /// <summary>X 轴标题（空 = 不显示）</summary>
        public static readonly DependencyProperty XAxisTitleProperty = DependencyProperty.Register(
            nameof(XAxisTitle), typeof(string), typeof(ScottPlotChartControl),
            new PropertyMetadata(string.Empty, OnXAxisTitleChanged));

        public string XAxisTitle
        {
            get => (string)GetValue(XAxisTitleProperty);
            set => SetValue(XAxisTitleProperty, value);
        }

        private static void OnXAxisTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ScottPlotChartControl { PlotView: not null } control)
            {
                return;
            }

            control.PlotView.Plot.Axes.Bottom.Label.Text = e.NewValue as string ?? string.Empty;
            control.QueueRender();
        }

        /// <summary>Y 轴标题（空 = 不显示）</summary>
        public static readonly DependencyProperty YAxisTitleProperty = DependencyProperty.Register(
            nameof(YAxisTitle), typeof(string), typeof(ScottPlotChartControl),
            new PropertyMetadata(string.Empty, OnYAxisTitleChanged));

        public string YAxisTitle
        {
            get => (string)GetValue(YAxisTitleProperty);
            set => SetValue(YAxisTitleProperty, value);
        }

        private static void OnYAxisTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ScottPlotChartControl { PlotView: not null } control)
            {
                return;
            }

            control.PlotView.Plot.Axes.Left.Label.Text = e.NewValue as string ?? string.Empty;
            control.QueueRender();
        }

        /// <summary>节流渲染间隔（毫秒，最小 10）</summary>
        public static readonly DependencyProperty RenderIntervalMsProperty = DependencyProperty.Register(
            nameof(RenderIntervalMs), typeof(int), typeof(ScottPlotChartControl),
            new PropertyMetadata(33, OnRenderIntervalMsChanged));

        public int RenderIntervalMs
        {
            get => (int)GetValue(RenderIntervalMsProperty);
            set => SetValue(RenderIntervalMsProperty, value);
        }

        private static void OnRenderIntervalMsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is ScottPlotChartControl control && e.NewValue is int ms && ms >= 10)
            {
                control._renderTimer.Interval = TimeSpan.FromMilliseconds(ms);
            }
        }

        #endregion

        #region 生命周期

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            _renderTimer.Start();
            if (!_languageHooked)
            {
                LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
                _languageHooked = true;
            }

            if (!_themeHooked)
            {
                ThemeManager.Instance.ThemeChanged += OnThemeChanged;
                _themeHooked = true;
            }

            // 页面切换期间主题可能已变更（Unloaded 已退订收不到 ThemeChanged），
            // 每次加载按当前主题重新应用配色，保证切回页面时图表与主题一致
            ApplyChartTheme();
            PlotView.Refresh();

            RebuildContextMenu();
        }

        private void OnControlUnloaded(object sender, RoutedEventArgs e)
        {
            _renderTimer.Stop();
            if (_languageHooked)
            {
                LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
                _languageHooked = false;
            }

            if (_themeHooked)
            {
                ThemeManager.Instance.ThemeChanged -= OnThemeChanged;
                _themeHooked = false;
            }
        }

        /// <summary>主题切换：重新应用图表配色并重绘（事件由 UI 线程触发）</summary>
        private void OnThemeChanged()
        {
            if (!IsLoaded)
            {
                return;
            }

            ApplyChartTheme();
            PlotView.Refresh();
        }

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "item[]")
            {
                RebuildContextMenu();
            }
        }

        private void OnRenderTimerTick(object? sender, EventArgs e)
        {
            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            ApplyAutoFollowZoom();
            PlotView.Refresh();
        }

        /// <summary>自动跟随缩放：有可见曲线数据时适配数据范围；无曲线数据时恢复默认范围</summary>
        private void ApplyAutoFollowZoom()
        {
            if (!_autoFollowZoom)
            {
                return;
            }

            if (_curves.Values.Any(entry => entry.Scatter.IsVisible && entry.Xs.Length > 0))
            {
                PlotView.Plot.Axes.AutoScale();
            }
            else
            {
                PlotView.Plot.Axes.SetLimits(DefaultXMin, DefaultXMax, DefaultYMin, DefaultYMax);
            }
        }

        private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            // 彻底禁用右键菜单：即使 ScottPlot 内部尝试弹出也拦截
            if (!EnableContextMenu)
            {
                e.Handled = true;
            }
        }

        #endregion

        #region 公共数据 API（线程安全）

        /// <summary>全量替换指定曲线；空数组等同于清除该曲线</summary>
        /// <param name="key">曲线唯一键</param>
        /// <param name="xs">横轴数据</param>
        /// <param name="ys">纵轴数据</param>
        /// <param name="color">可选颜色（#RRGGBB，或 ScottPlot 约定的 #RRGGBBAA），缺省由 ScottPlot 自动分配</param>
        /// <param name="label">图例标签，缺省使用 <paramref name="key"/></param>
        /// <param name="dashed">true=虚线（默认 false=实线，向后兼容既有调用）</param>
        public void SetCurve(string key, double[] xs, double[] ys, string? color = null, string? label = null, bool dashed = false)
        {
            RunOnUI(() =>
            {
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }

                RemoveCurveCore(key);
                if (xs is null || ys is null || xs.Length == 0 || ys.Length == 0)
                {
                    QueueRender();
                    return;
                }

                Scatter scatter = string.IsNullOrWhiteSpace(color)
                    ? PlotView.Plot.Add.Scatter(xs, ys)
                    : PlotView.Plot.Add.Scatter(xs, ys, Color.FromHex(color));
                scatter.LegendText = string.IsNullOrEmpty(label) ? key : label;
                scatter.LineWidth = 1.5f;
                scatter.MarkerSize = 0;
                scatter.LineStyle.Pattern = dashed ? LinePattern.Dashed : LinePattern.Solid;
                _curves[key] = new CurveEntry { Scatter = scatter, Xs = xs, Ys = ys };

                // 保持十字光标与提示框置顶渲染
                MoveToTop(_crosshair);
                MoveToTop(_tooltip);
                QueueRender();
            });
        }

        /// <summary>在指定 X 处绘制一条跨全高的竖线（虚线，默认）；用于区间端点/范围叠加。</summary>
        /// <param name="key">竖线唯一键</param>
        /// <param name="x">竖线所在 X 坐标</param>
        /// <param name="color">可选颜色（#RRGGBB 或 #RRGGBBAA），缺省由 ScottPlot 自动分配</param>
        /// <param name="label">图例标签，缺省使用 <paramref name="key"/></param>
        /// <param name="dashed">true=虚线（默认），false=实线</param>
        public void SetVerticalLine(string key, double x, string? color = null, string? label = null, bool dashed = true)
        {
            RunOnUI(() =>
            {
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }

                RemoveLineCore(key);
                VerticalLine line = PlotView.Plot.Add.VerticalLine(x);
                line.LineStyle.Width = 1;
                line.LineStyle.Pattern = dashed ? LinePattern.Dashed : LinePattern.Solid;
                if (!string.IsNullOrWhiteSpace(color))
                {
                    line.LineStyle.Color = Color.FromHex(color);
                }

                line.LegendText = string.IsNullOrEmpty(label) ? key : label;
                _lines[key] = new LineEntry { Plottable = line };

                MoveToTop(_crosshair);
                MoveToTop(_tooltip);
                QueueRender();
            });
        }

        /// <summary>在指定 Y 处绘制一条跨全宽的横线（虚线，默认）；用于 Y 判定范围/阈值叠加。</summary>
        /// <param name="key">横线唯一键</param>
        /// <param name="y">横线所在 Y 坐标</param>
        /// <param name="color">可选颜色（#RRGGBB 或 #RRGGBBAA），缺省由 ScottPlot 自动分配</param>
        /// <param name="label">图例标签，缺省使用 <paramref name="key"/></param>
        /// <param name="dashed">true=虚线（默认），false=实线</param>
        public void SetHorizontalLine(string key, double y, string? color = null, string? label = null, bool dashed = true)
        {
            RunOnUI(() =>
            {
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }

                RemoveLineCore(key);
                HorizontalLine line = PlotView.Plot.Add.HorizontalLine(y);
                line.LineStyle.Width = 1;
                line.LineStyle.Pattern = dashed ? LinePattern.Dashed : LinePattern.Solid;
                if (!string.IsNullOrWhiteSpace(color))
                {
                    line.LineStyle.Color = Color.FromHex(color);
                }

                line.LegendText = string.IsNullOrEmpty(label) ? key : label;
                _lines[key] = new LineEntry { Plottable = line };

                MoveToTop(_crosshair);
                MoveToTop(_tooltip);
                QueueRender();
            });
        }

        /// <summary>沿 X 轴绘制填充区间带（x1~x2 全高）；用于判定/选择/检测范围的底色。<br/>
        /// 颜色以 #RRGGBB 传入时自动降低透明度，避免遮盖曲线。</summary>
        /// <param name="key">区间带唯一键</param>
        /// <param name="x1">区间起点</param>
        /// <param name="x2">区间终点</param>
        /// <param name="color">可选颜色（#RRGGBB）</param>
        public void SetHorizontalSpan(string key, double x1, double x2, string? color = null)
        {
            RunOnUI(() =>
            {
                if (string.IsNullOrEmpty(key) || double.IsNaN(x1) || double.IsNaN(x2) || x1 == x2)
                {
                    return;
                }

                RemoveSpanCore(key);
                HorizontalSpan span = PlotView.Plot.Add.HorizontalSpan(Math.Min(x1, x2), Math.Max(x1, x2));
                if (!string.IsNullOrWhiteSpace(color))
                {
                    span.FillColor = Color.FromHex(WithSoftAlpha(color));
                }

                _spans[key] = new SpanEntry { Span = span };

                MoveToTop(_crosshair);
                MoveToTop(_tooltip);
                QueueRender();
            });
        }

        /// <summary>沿 Y 轴绘制填充区间带（y1~y2 全宽）；用于 Y 判定范围的底色。</summary>
        /// <param name="key">区间带唯一键</param>
        /// <param name="y1">区间起点</param>
        /// <param name="y2">区间终点</param>
        /// <param name="color">可选颜色（#RRGGBB）</param>
        public void SetVerticalSpan(string key, double y1, double y2, string? color = null)
        {
            RunOnUI(() =>
            {
                if (string.IsNullOrEmpty(key) || double.IsNaN(y1) || double.IsNaN(y2) || y1 == y2)
                {
                    return;
                }

                RemoveSpanCore(key);
                VerticalSpan span = PlotView.Plot.Add.VerticalSpan(Math.Min(y1, y2), Math.Max(y1, y2));
                if (!string.IsNullOrWhiteSpace(color))
                {
                    span.FillColor = Color.FromHex(WithSoftAlpha(color));
                }

                _spans[key] = new SpanEntry { Span = span };

                MoveToTop(_crosshair);
                MoveToTop(_tooltip);
                QueueRender();
            });
        }

        /// <summary>颜色串加半透明后缀（已是 #RRGGBBAA 形态则原样返回）</summary>
        private static string WithSoftAlpha(string color) =>
            color.Length == 7 ? color + "33" : color;

        /// <summary>清除指定竖线</summary>
        public void RemoveLine(string key)
        {
            RunOnUI(() =>
            {
                RemoveLineCore(key);
                QueueRender();
            });
        }

        /// <summary>清除全部叠加线（竖线/横线）与区间带</summary>
        public void ClearLines()
        {
            RunOnUI(() =>
            {
                foreach (string key in _lines.Keys.ToList())
                {
                    RemoveLineCore(key);
                }

                foreach (string key in _spans.Keys.ToList())
                {
                    RemoveSpanCore(key);
                }

                QueueRender();
            });
        }

        /// <summary>移除指定区间带</summary>
        public void RemoveSpan(string key)
        {
            RunOnUI(() =>
            {
                RemoveSpanCore(key);
                QueueRender();
            });
        }

        /// <summary>清除全部区间带</summary>
        public void ClearSpans()
        {
            RunOnUI(() =>
            {
                foreach (string key in _spans.Keys.ToList())
                {
                    RemoveSpanCore(key);
                }

                QueueRender();
            });
        }

        /// <summary>清除指定曲线</summary>
        public void ClearCurve(string key)
        {
            RunOnUI(() =>
            {
                RemoveCurveCore(key);
                QueueRender();
            });
        }

        /// <summary>切换指定曲线显隐（数据保留，仅改渲染可见性；曲线不存在时忽略）</summary>
        /// <param name="key">曲线唯一键（与 <see cref="SetCurve"/> 的 key 一致）</param>
        /// <param name="visible">true=显示，false=隐藏</param>
        public void SetCurveVisible(string key, bool visible)
        {
            RunOnUI(() =>
            {
                if (_curves.TryGetValue(key, out CurveEntry? entry) && entry.Scatter.IsVisible != visible)
                {
                    entry.Scatter.IsVisible = visible;
                    QueueRender();
                }
            });
        }

        /// <summary>清除全部曲线（连带清除叠加线与区间带）</summary>
        public void ClearCurves()
        {
            RunOnUI(() =>
            {
                foreach (string key in _curves.Keys.ToList())
                {
                    RemoveCurveCore(key);
                }

                foreach (string key in _lines.Keys.ToList())
                {
                    RemoveLineCore(key);
                }

                foreach (string key in _spans.Keys.ToList())
                {
                    RemoveSpanCore(key);
                }

                QueueRender();
            });
        }

        /// <summary>设置测试项标注点（圆点 + 文本标签）</summary>
        /// <param name="key">标注唯一键</param>
        /// <param name="x">横轴坐标</param>
        /// <param name="y">纵轴坐标</param>
        /// <param name="label">标注文本</param>
        /// <param name="color">标点颜色（#RRGGBB，或 ScottPlot 约定的 #RRGGBBAA）</param>
        /// <param name="labelColor">文字颜色（空 = 跟随标点颜色）</param>
        /// <param name="showLabel">是否显示文字标签（false = 仅显示标点）</param>
        /// <param name="markerVisible">是否显示标点（false = 不显示标点）</param>
        public void SetMarker(string key, double x, double y, string label, string color, string? labelColor = null, bool showLabel = true, bool markerVisible = true)
        {
            RunOnUI(() =>
            {
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }

                RemoveMarkerCore(key);
                Color markerColor = ResolveColor(color, Color.FromHex("#E74C3C"));
                Color textColor = ResolveColor(labelColor, markerColor);

                Marker marker = PlotView.Plot.Add.Marker(x, y, MarkerShape.FilledCircle, 10, markerColor);
                marker.IsVisible = markerVisible;
                Text text = PlotView.Plot.Add.Text(label, x, y);
                text.OffsetX = 12;
                text.OffsetY = -16;
                text.LabelStyle.FontName = ChartFontName;
                text.LabelStyle.FontSize = (float)ChartFontSize;
                text.LabelStyle.ForeColor = textColor;
                text.LabelStyle.Bold = true;
                text.IsVisible = showLabel;

                _markers[key] = new MarkerEntry { Marker = marker, Label = text };

                MoveToTop(_crosshair);
                MoveToTop(_tooltip);
                QueueRender();
            });
        }

        /// <summary>解析颜色串（空或非法时回退指定颜色，避免标注绘制抛异常）</summary>
        private static Color ResolveColor(string? value, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            try
            {
                return Color.FromHex(value);
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        /// <summary>移除指定标注点</summary>
        public void RemoveMarker(string key)
        {
            RunOnUI(() =>
            {
                RemoveMarkerCore(key);
                QueueRender();
            });
        }

        /// <summary>清除全部标注点</summary>
        public void ClearMarkers()
        {
            RunOnUI(() =>
            {
                foreach (string key in _markers.Keys.ToList())
                {
                    RemoveMarkerCore(key);
                }

                QueueRender();
            });
        }

        /// <summary>坐标轴自动缩放至全部数据</summary>
        public void AutoAxis()
        {
            RunOnUI(() =>
            {
                PlotView.Plot.Axes.AutoScale();
                QueueRender();
            });
        }

        /// <summary>把 X 视图限制到指定区间（Y 轴按全部数据自适应）；用于预览页的节点范围聚焦。</summary>
        /// <param name="xMin">X 下界</param>
        /// <param name="xMax">X 上界（非法或倒置时忽略）</param>
        public void SetViewLimits(double xMin, double xMax)
        {
            RunOnUI(() =>
            {
                if (double.IsNaN(xMin) || double.IsNaN(xMax) || xMin >= xMax)
                {
                    return;
                }

                PlotView.Plot.Axes.AutoScale();
                AxisLimits limits = PlotView.Plot.Axes.GetLimits();
                PlotView.Plot.Axes.SetLimits(xMin, xMax, limits.Bottom, limits.Top);
                QueueRender();
            });
        }

        /// <summary>请求重绘（节流：下一次渲染 tick 合并执行）</summary>
        public void QueueRender()
        {
            _dirty = true;
        }

        #endregion

        #region 十字光标

        private void OnPlotMouseMove(object sender, MouseEventArgs e)
        {
            if (!EnableCrosshair || !_showNearestPoint || _curves.Count == 0)
            {
                HideCrosshair();
                return;
            }

            ScottPlot.Pixel mousePixel = GetMousePixel(e);
            Coordinates mouseLocation = PlotView.Plot.GetCoordinates(mousePixel);

            // 按添加顺序遍历曲线，取第一个命中点
            foreach (CurveEntry entry in _curves.Values)
            {
                if (!entry.Scatter.IsVisible)
                {
                    continue;
                }

                DataPoint nearest = entry.Scatter.GetNearest(mouseLocation, PlotView.Plot.LastRender, NearestMaxDistance);
                if (!nearest.IsReal)
                {
                    continue;
                }

                Coordinates location = nearest.Coordinates;
                _crosshair.Position = location;
                _crosshair.IsVisible = true;
                _tooltip.Location = location;
                _tooltip.LabelStyle.Text = $"X: {location.X:F2}    Y: {location.Y:F2}";
                _tooltip.IsVisible = true;
                PlotView.Refresh();
                return;
            }

            HideCrosshair();
        }

        private void OnPlotMouseLeave(object sender, MouseEventArgs e)
        {
            HideCrosshair();
        }

        private void HideCrosshair()
        {
            if (_crosshair is { IsVisible: false } && _tooltip is { IsVisible: false })
            {
                return;
            }

            _crosshair.IsVisible = false;
            _tooltip.IsVisible = false;
            PlotView.Refresh();
        }

        private ScottPlot.Pixel GetMousePixel(MouseEventArgs e)
        {
            // WPF 像素 → ScottPlot 像素（乘以 DPI 缩放系数）
            System.Windows.Point position = e.GetPosition(PlotView);
            float scale = PlotView.DisplayScale;
            return new ScottPlot.Pixel((float)position.X * scale, (float)position.Y * scale);
        }

        #endregion

        #region 右键菜单

        /// <summary>按当前语言重建汉化右键菜单</summary>
        private void RebuildContextMenu()
        {
            _plotMenu.Clear();
            if (!EnableContextMenu)
            {
                return;
            }

            ILanguageProvider language = LanguageManager.Instance;
            _plotMenu.Add(language["SPC_SaveImage"], _ => SaveChartImage());
            _plotMenu.Add(language["SPC_AutoScale"], _ =>
            {
                PlotView.Plot.Axes.AutoScale();
                PlotView.Refresh();
            });
            _plotMenu.Add(language["SPC_RestoreDefaultView"], _ => RestoreDefaultView());
            // 开关项：勾选状态由菜单模板画在左侧图标列（文字不加任何前缀），与普通项左对齐
            _plotMenu.AddToggle(language["SPC_ToggleGrid"], _gridVisible, _ => ToggleGrid());
            _plotMenu.AddToggle(language["SPC_ToggleGridDashed"], _gridDashed, _ => ToggleGridDashed());
            _plotMenu.AddToggle(language["SPC_ToggleLegend"], _legendVisible, _ => ToggleLegend());
            _plotMenu.AddSeparator();
            _plotMenu.AddToggle(language["SPC_ToggleNearestPoint"], _showNearestPoint, _ => ToggleNearestPoint());
            _plotMenu.AddToggle(language["SPC_AutoFollowZoom"], AutoFollowZoom, _ => ToggleAutoFollowZoom());
            _plotMenu.AddSeparator();
            _plotMenu.Add(language["SPC_CopyData"], _ => CopyDataToClipboard());
        }

        private void ToggleGrid()
        {
            _gridVisible = !_gridVisible;
            if (_gridVisible)
            {
                PlotView.Plot.ShowGrid();
                ApplyGridPattern();
            }
            else
            {
                PlotView.Plot.HideGrid();
            }

            PlotView.Refresh();
            RebuildContextMenu();
        }

        private void ToggleLegend()
        {
            _legendVisible = !_legendVisible;
            if (_legendVisible)
            {
                PlotView.Plot.ShowLegend();
            }
            else
            {
                PlotView.Plot.HideLegend();
            }

            PlotView.Refresh();
            RebuildContextMenu();
        }

        private void ToggleGridDashed()
        {
            _gridDashed = !_gridDashed;
            ApplyGridPattern();
            PlotView.Refresh();
            RebuildContextMenu();
        }

        private void ToggleNearestPoint()
        {
            _showNearestPoint = !_showNearestPoint;
            if (!_showNearestPoint)
            {
                HideCrosshair();
            }

            RebuildContextMenu();
        }

        private void ToggleAutoFollowZoom()
        {
            // 走依赖属性回调，同步 _autoFollowZoom 状态
            AutoFollowZoom = !AutoFollowZoom;
            RebuildContextMenu();
        }

        /// <summary>恢复默认显示范围（工位设置 DefaultXMin~DefaultXMax / DefaultYMin~DefaultYMax）</summary>
        private void RestoreDefaultView()
        {
            PlotView.Plot.Axes.SetLimits(DefaultXMin, DefaultXMax, DefaultYMin, DefaultYMax);
            PlotView.Refresh();
        }

        /// <summary>应用网格线型（实线/虚线）到网格线（5.0.56 仅有 MajorLinePattern；次网格线默认不可见，无需同步）</summary>
        private void ApplyGridPattern()
        {
            PlotView.Plot.Grid.MajorLinePattern = _gridDashed ? LinePattern.Dashed : LinePattern.Solid;
        }

        /// <summary>
        /// 统一应用图表字体：刻度标签、轴标题、总标题、图例、十字光标、标注与提示文本。
        /// 字体名固定使用 <see cref="ChartFontName"/>（ScottPlot 对 "Microsoft YaHei" 匹配失败会回退 Segoe UI 导致中文乱码）。
        /// </summary>
        private void ApplyChartFonts()
        {
            Plot plot = PlotView.Plot;
            float size = (float)ChartFontSize;
            IAxis[] axes = [plot.Axes.Bottom, plot.Axes.Left, plot.Axes.Top, plot.Axes.Right];

            foreach (IAxis axis in axes)
            {
                axis.TickLabelStyle.FontName = ChartFontName;
                axis.TickLabelStyle.FontSize = size;
                axis.Label.FontName = ChartFontName;
                axis.Label.FontSize = size;
            }

            plot.Axes.Title.Label.FontName = ChartFontName;
            plot.Axes.Title.Label.FontSize = size;

            plot.Legend.FontName = ChartFontName;
            plot.Legend.FontSize = size;

            _crosshair.FontName = ChartFontName;
            _crosshair.FontSize = size;

            _tooltip.LabelStyle.FontName = ChartFontName;
            _tooltip.LabelStyle.FontSize = size;

            foreach (MarkerEntry entry in _markers.Values)
            {
                entry.Label.LabelStyle.FontName = ChartFontName;
                entry.Label.LabelStyle.FontSize = size;
            }
        }

        /// <summary>
        /// 应用当前主题配色：图外/数据区背景、轴与标题文字、网格线、图例、十字光标。
        /// 颜色取自应用资源字典语义键（RegionBrush/PrimaryTextBrush/BorderBrush），
        /// 随明暗主题自动翻转；资源缺失时按数据区背景亮度回退黑白配色。
        /// </summary>
        private void ApplyChartTheme()
        {
            Plot plot = PlotView.Plot;

            MediaColor dataBackground = GetThemeColor("RegionBrush", System.Windows.Media.Colors.White);
            bool dark = IsDarkColor(dataBackground);
            MediaColor text = GetThemeColor("PrimaryTextBrush", dark ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black);
            MediaColor border = GetThemeColor("BorderBrush", dark
                ? MediaColor.FromRgb(0x55, 0x55, 0x55)
                : MediaColor.FromRgb(0xD0, 0xD0, 0xD0));

            plot.FigureBackground.Color = ToScottColor(dataBackground);
            plot.DataBackground.Color = ToScottColor(dataBackground);
            plot.Axes.Color(ToScottColor(text));
            plot.Axes.Title.Label.ForeColor = ToScottColor(text);
            plot.Grid.MajorLineColor = ToScottColor(border, 0x88);
            plot.Legend.BackgroundColor = ToScottColor(dataBackground, 0xE6);
            plot.Legend.FontColor = ToScottColor(text);

            // 十字光标线随文字色淡化（明暗主题下均清晰可见）
            _crosshair.LineColor = ToScottColor(text, 0x8C);
        }

        /// <summary>读取主题资源色（Brush 或 Color；缺失/不可用时返回回退色）</summary>
        private static MediaColor GetThemeColor(string key, MediaColor fallback)
        {
            try
            {
                object? resource = Application.Current?.TryFindResource(key);
                return resource switch
                {
                    MediaBrush brush => brush.Color,
                    MediaColor color => color,
                    _ => fallback,
                };
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        /// <summary>按感知亮度判定深色（决定主题资源缺失时的文字/网格回退色）</summary>
        private static bool IsDarkColor(MediaColor color)
        {
            return (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0 < 0.5;
        }

        /// <summary>System.Windows.Media.Color → ScottPlot.Color（可指定透明度）</summary>
        private static ScottPlot.Color ToScottColor(MediaColor color, byte alpha = 255)
        {
            return new ScottPlot.Color(color.R, color.G, color.B, alpha);
        }

        private void SaveChartImage()
        {
            Microsoft.Win32.SaveFileDialog dialog = new()
            {
                FileName = $"Chart_{DateTime.Now:yyyyMMdd_HHmmss}",
                Filter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg|BMP (*.bmp)|*.bmp|SVG (*.svg)|*.svg",
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            int width = Math.Max((int)ActualWidth, 800);
            int height = Math.Max((int)ActualHeight, 600);
            string path = dialog.FileName;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".jpg":
                case ".jpeg":
                    PlotView.Plot.SaveJpeg(path, width, height);
                    break;
                case ".bmp":
                    PlotView.Plot.SaveBmp(path, width, height);
                    break;
                case ".svg":
                    PlotView.Plot.SaveSvg(path, width, height);
                    break;
                default:
                    PlotView.Plot.SavePng(path, width, height);
                    break;
            }
        }

        /// <summary>
        /// 渲染当前图表为 PNG 字节（含 Marker/图例，独立于屏幕渲染；数据持久化截图专用）。
        /// 需在 UI 线程调用，非 UI 线程将同步调度到 Dispatcher 执行；图表不可用时返回 null。
        /// </summary>
        /// <param name="width">图片宽度（像素）</param>
        /// <param name="height">图片高度（像素）</param>
        public byte[]? GetChartImagePng(int width = 1280, int height = 720)
        {
            if (PlotView?.Plot is null)
            {
                return null;
            }

            if (!Dispatcher.CheckAccess())
            {
                return Dispatcher.Invoke(() => GetChartImagePng(width, height));
            }

            // ScottPlot 5 仅提供路径导出（SavePng），经临时文件中转字节流
            string tempPath = Path.Combine(Path.GetTempPath(), $"AppFramework_Chart_{Guid.NewGuid():N}.png");
            try
            {
                PlotView.Plot.SavePng(tempPath, width, height);
                return File.ReadAllBytes(tempPath);
            }
            finally
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // 临时文件清理失败不影响截图字节流
                }
            }
        }

        private void CopyDataToClipboard()
        {
            if (_curves.Count == 0)
            {
                return;
            }

            StringBuilder builder = new();
            foreach (KeyValuePair<string, CurveEntry> pair in _curves)
            {
                builder.AppendLine($"[{pair.Key}] ({pair.Value.Xs.Length} points)");
                builder.AppendLine("X\tY");
                for (int i = 0; i < pair.Value.Xs.Length; i++)
                {
                    builder.Append(pair.Value.Xs[i]).Append('\t').AppendLine(pair.Value.Ys[i].ToString());
                }

                builder.AppendLine();
            }

            Clipboard.SetText(builder.ToString());
        }

        #endregion

        #region 内部辅助

        /// <summary>调度到 UI 线程执行（调用方线程安全）</summary>
        private void RunOnUI(Action action)
        {
            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.BeginInvoke(action);
            }
        }

        /// <summary>将 plottable 移到渲染列表末尾（置顶渲染）</summary>
        private void MoveToTop(IPlottable plottable)
        {
            List<IPlottable> list = PlotView.Plot.PlottableList;
            if (list.Remove(plottable))
            {
                list.Add(plottable);
            }
        }

        private void RemoveCurveCore(string key)
        {
            if (_curves.Remove(key, out CurveEntry? entry))
            {
                PlotView.Plot.Remove(entry.Scatter);
            }
        }

        private void RemoveLineCore(string key)
        {
            if (_lines.Remove(key, out LineEntry? entry))
            {
                PlotView.Plot.Remove(entry.Plottable);
            }
        }

        private void RemoveSpanCore(string key)
        {
            if (_spans.Remove(key, out SpanEntry? entry))
            {
                PlotView.Plot.Remove(entry.Span);
            }
        }

        private void RemoveMarkerCore(string key)
        {
            if (_markers.Remove(key, out MarkerEntry? entry))
            {
                PlotView.Plot.Remove(entry.Marker);
                PlotView.Plot.Remove(entry.Label);
            }
        }

        #endregion
    }
}
