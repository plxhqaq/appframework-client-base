using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Module;
using AppFramework.ViewModels.Home;
// 项目启用 WinForms（隐式引入 System.Drawing），Size 需明确指向 WPF 的
using Size = System.Windows.Size;

namespace AppFramework.View.Home
{
    /// <summary>
    /// 工位页面渲染桥（MVVM 下 View 行为）：
    /// 定时拉取 <see cref="IStationRuntime.GetLiveCurves"/> 快照驱动图表（与数据处理引擎输入一致，
    /// 曲线数量/键/颜色/图例由模块声明），
    /// 结果就绪时按测试项标注 Marker（标点/文字显隐与颜色来自档案中的输出节点配置）。
    /// DataTemplate 实例化 → 无参构造 + DataContext 绑定（文档化例外）。
    /// 基类由 XAML 生成部分提供（项目启用 WinForms，避免 UserControl 二义性）。
    /// </summary>
    public partial class StationView
    {
        private const string OkMarkerColor = "#2ECC71";
        private const string NgMarkerColor = "#E74C3C";

        /// <summary>顶栏实时通道读数刷新间隔（与设备调试卡片同节奏 200ms；曲线仍按帧刷新）</summary>
        private static readonly TimeSpan ChannelReadoutInterval = TimeSpan.FromMilliseconds(200);

        /// <summary>底部测试项区下限（px）：取改造前的固定高度 200，测试项少时不比原来矮，约 6 行</summary>
        private const double TestItemsMinHeight = 200;

        /// <summary>底部测试项区上限（px）：卡片再高也不让列表无限长，约 12 行，再多就滚动</summary>
        private const double TestItemsMaxHeight = 340;

        /// <summary>底部测试项区占卡片高度的比例（卡片矮时自动退让，优先保图表，避免整页被测试项撑出滚动）</summary>
        private const double TestItemsHeightRatio = 0.42;

        private readonly DispatcherTimer _renderTimer;
        private StationViewModel? _viewModel;

        /// <summary>上次拉取通道读数的时刻（UTC，与曲线刷新共用定时器做节流）</summary>
        private DateTime _lastChannelReadoutAt = DateTime.MinValue;

        /// <summary>各曲线上次渲染的数据点数（按数据源键脏检查，长度未变跳过重绘）</summary>
        private readonly Dictionary<string, int> _lastCurveCounts = [];

        private bool _showComputedCurves;

        /// <summary>面板截图临时重排期间为 true：此间 RootGrid 尺寸是人为放大的，不拿它去收口测试项高度</summary>
        private bool _capturingPanel;

        public StationView()
        {
            InitializeComponent();

            _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33),
            };
            _renderTimer.Tick += OnRenderTick;

            DataContextChanged += OnDataContextChanged;
            RootGrid.SizeChanged += OnRootGridSizeChanged;
            Loaded += (_, _) =>
            {
                _renderTimer.Start();

                // 返回首页时按最新软件设置刷新图表标题与默认范围（设置页修改后即生效）
                _viewModel?.RefreshChartSettings();

                // 扫码枪绑定/取码方式可能已在设置页变更：刷新工位码展示条件
                _viewModel?.RefreshIdentifyCodeVisibility();
            };
            Unloaded += (_, _) => _renderTimer.Stop();
        }

        // ---- 测试项区高度 ----

        /// <summary>
        /// 底部测试项区高度上限按卡片高度收口：<see cref="TestItemsHeightRatio"/> × 卡片高，夹在
        /// [<see cref="TestItemsMinHeight"/>, <see cref="TestItemsMaxHeight"/>] 内。
        /// 矮卡片（多工位平铺）先把高度让给图表，避免图表压到下限后底部还撑着把整页顶出滚动条；
        /// 实际高度仍由内容决定（ScrollViewer 在 Auto 行内，内容少就只占所需高度）。
        /// </summary>
        private void OnRootGridSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_capturingPanel || !e.HeightChanged)
            {
                return;
            }

            TestItemsScroll.MaxHeight = Math.Clamp(RootGrid.ActualHeight * TestItemsHeightRatio,
                TestItemsMinHeight, TestItemsMaxHeight);
        }

        // ---- 曲线快照轮询（长度脏检查，未变化跳过重绘） ----

        private void OnRenderTick(object? sender, EventArgs e)
        {
            // 顶栏实时通道读数：先于运行时判空（读数来源自持调试上下文），完成测试展示输出曲线期间照常刷新
            RefreshChannelReadout();

            IStationRuntime? runtime = _viewModel?.Runtime;
            if (runtime is null)
            {
                return;
            }

            // 完成后展示数据链输出曲线期间暂停采集曲线回填（复位见 OnChartReset）
            if (_showComputedCurves)
            {
                return;
            }

            // 通用 N 曲线：键/颜色/图例均由模块快照声明
            foreach (LiveCurveSnapshot curve in runtime.GetLiveCurves())
            {
                if (_lastCurveCounts.TryGetValue(curve.Key, out int last) && last == curve.X.Length)
                {
                    continue;
                }

                Chart.SetCurve(curve.Key, curve.X, curve.Y,
                    color: curve.ColorHex,
                    label: LanguageManager.Instance[curve.LabelKey]);
                _lastCurveCounts[curve.Key] = curve.X.Length;
            }
        }

        /// <summary>
        /// 按 <see cref="ChannelReadoutInterval"/> 节流刷新顶栏通道读数（模块未贡献读数来源时为无操作）；
        /// 每行文本就地更新，值未变化不触发通知。
        /// </summary>
        private void RefreshChannelReadout()
        {
            if (_viewModel is null)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (now - _lastChannelReadoutAt < ChannelReadoutInterval)
            {
                return;
            }

            _lastChannelReadoutAt = now;
            _viewModel.RefreshChannelReadout();
        }

        // ---- ViewModel 事件桥 ----

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DetachViewModel(e.OldValue as StationViewModel);
            _viewModel = e.NewValue as StationViewModel;
            // 换绑工位后立即刷新读数（不沿用上一工位的节流窗口）
            _lastChannelReadoutAt = DateTime.MinValue;
            AttachViewModel(_viewModel);
        }

        private void AttachViewModel(StationViewModel? viewModel)
        {
            if (viewModel is null)
            {
                return;
            }

            viewModel.ResultsReady += OnResultsReady;
            viewModel.ChartReset += OnChartReset;

            // 数据持久化截图提供者（视图挂载期间有效）
            viewModel.ChartImageProvider = CaptureChartImage;
            viewModel.PanelImageProvider = CapturePanelImage;
        }

        private void DetachViewModel(StationViewModel? viewModel)
        {
            if (viewModel is null)
            {
                return;
            }

            viewModel.ResultsReady -= OnResultsReady;
            viewModel.ChartReset -= OnChartReset;
            viewModel.ChartImageProvider = null;
            viewModel.PanelImageProvider = null;
        }

        // ---- 测试项 Marker 标注 ----

        private void OnResultsReady(object? sender, EventArgs e)
        {
            Chart.ClearMarkers();
            RefreshComputedCurves();
            if (_viewModel is null)
            {
                return;
            }

            foreach (TestItemResultViewModel item in _viewModel.TestItems)
            {
                ApplyMarker(item);
            }

            Chart.AutoAxis();
        }

        /// <summary>
        /// 测试完成显示数据链输出曲线（需求 B）：收集「曲线输出」后处理节点中勾选
        /// 「显示到界面」的输出曲线；有条目时清除采集曲线后仅显示输出曲线，
        /// 无条目保持实时采集曲线（截图在首个 await 前同步获取，含输出曲线）。
        /// </summary>
        private void RefreshComputedCurves()
        {
            List<CurveDisplayEntry> entries = _viewModel?.Runtime.CurrentResult?.CurveDisplayRequests
                .SelectMany(request => request.Entries)
                .Where(entry => entry.ShowOnChart && entry.Curve is { Count: > 0 })
                .ToList() ?? [];

            if (entries.Count == 0)
            {
                return;
            }

            _showComputedCurves = true;
            Chart.ClearCurves();
            _lastCurveCounts.Clear();

            for (int i = 0; i < entries.Count; i++)
            {
                CurveDisplayEntry entry = entries[i];
                Chart.SetCurve($"Computed{i}", entry.Curve!.X, entry.Curve.Y,
                    color: entry.Color,
                    label: entry.SourceName);

                // 包络显示开关开启时：以虚线叠加上下限包络线（载荷由曲线输出工具采样填充）
                if (entry.Envelope is { } env)
                {
                    Chart.SetCurve($"EnvUp{i}", env.UpperX, env.UpperY, color: env.Color, label: null, dashed: true);
                    Chart.SetCurve($"EnvLow{i}", env.LowerX, env.LowerY, color: env.Color, label: null, dashed: true);
                }
            }
        }

        private void ApplyMarker(TestItemResultViewModel item)
        {
            if (item.Marker is not { } marker)
            {
                return;
            }

            // 标点/文字显隐与颜色来自数据链输出节点（后处理输出）配置，由档案预先决定：
            // 标点色空→按判定结果自动 OK 绿/NG 红；文字色空→跟随标点色
            string markerColor = string.IsNullOrWhiteSpace(item.MarkerColor)
                ? (item.IsOk ? OkMarkerColor : NgMarkerColor)
                : item.MarkerColor;
            string labelColor = string.IsNullOrWhiteSpace(item.MarkerLabelColor) ? markerColor : item.MarkerLabelColor;
            Chart.SetMarker(item.StepName, marker.X, marker.Y, item.StepName, markerColor, labelColor, item.MarkerShowLabel, item.MarkerVisible);
        }

        private void OnChartReset(object? sender, EventArgs e)
        {
            _showComputedCurves = false;
            Chart.ClearCurves();
            Chart.ClearMarkers();
            _lastCurveCounts.Clear();
        }

        // ---- 数据持久化截图 ----

        /// <summary>图表截图：ScottPlot SavePng 独立渲染（含 Marker 与图例）</summary>
        private byte[]? CaptureChartImage()
        {
            return Chart.GetChartImagePng();
        }

        /// <summary>
        /// 工位面板截图：RenderTargetBitmap 截取本视图根 Border 的渲染像素
        /// （含 RegionBrush 背景与边框，随当前明暗主题；截取内层 Grid 会得到透明背景图片）。
        /// 截图前把「测试项」滚动区临时展开到全内容高度、并钉住图表高度后整体重排，
        /// 使滚动条之外的测试项也进入图片（RenderTargetBitmap 只能渲染已排布的像素，
        /// 未展开时它们被 ScrollViewer 裁掉）；渲染完在 finally 恢复，屏幕布局不受影响。
        /// 未加载或尺寸为 0 时返回 null（对应计划“各失败记 null”）。
        /// </summary>
        private byte[]? CapturePanelImage()
        {
            if (!IsLoaded || RootBorder.ActualWidth <= 0 || RootBorder.ActualHeight <= 0)
            {
                return null;
            }

            // 先把当前布局跑完，保证下面改的属性不带着未处理的脏标记进入手工排布
            UpdateLayout();

            // 记录屏上状态，截图结束原样恢复
            double scrollMinHeight = TestItemsScroll.MinHeight;
            double scrollMaxHeight = TestItemsScroll.MaxHeight;
            ScrollBarVisibility scrollBarVisibility = TestItemsScroll.VerticalScrollBarVisibility;
            double scrollOffset = TestItemsScroll.VerticalOffset;
            double chartHeight = Chart.ActualHeight;

            _capturingPanel = true;
            try
            {
                // 滚动区放开上下限并隐藏滚动条（高度交给内容），图表钉住屏上高度，重排时不跟着伸缩
                TestItemsScroll.MinHeight = 0;
                TestItemsScroll.MaxHeight = double.PositiveInfinity;
                TestItemsScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                if (chartHeight > 0)
                {
                    Chart.Height = chartHeight;
                }

                // 宽度不变、高度不限地重排整个面板：Auto 行（测试项）自然撑到全内容高度
                double width = RootBorder.ActualWidth;
                RootBorder.Measure(new Size(width, double.PositiveInfinity));
                RootBorder.Arrange(new Rect(0, 0, width, RootBorder.DesiredSize.Height));

                double height = RootBorder.ActualHeight;
                if (height <= 0)
                {
                    return null;
                }

                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                RenderTargetBitmap bitmap = new(
                    (int)Math.Ceiling(width * dpi.DpiScaleX),
                    (int)Math.Ceiling(height * dpi.DpiScaleY),
                    dpi.PixelsPerInchX,
                    dpi.PixelsPerInchY,
                    PixelFormats.Pbgra32);
                bitmap.Render(RootBorder);

                PngBitmapEncoder encoder = new();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using MemoryStream stream = new();
                encoder.Save(stream);
                return stream.ToArray();
            }
            finally
            {
                // 恢复屏上布局：撤销临时高度并作废本次测量/排布缓存，父级随即按原约束重排
                Chart.ClearValue(HeightProperty);
                TestItemsScroll.MinHeight = scrollMinHeight;
                TestItemsScroll.MaxHeight = scrollMaxHeight;
                TestItemsScroll.VerticalScrollBarVisibility = scrollBarVisibility;

                RootBorder.InvalidateMeasure();
                RootBorder.InvalidateArrange();
                UpdateLayout();
                _capturingPanel = false;

                TestItemsScroll.ScrollToVerticalOffset(scrollOffset);
            }
        }
    }
}
