// ============================================================================
//  文件：ServoPressStationView.xaml.cs
//  说明：伺服压机自定义工位主页的后台代码，只负责视图内聚的两件事：
//        1. 把主页 VM 每 200ms 产出的曲线原始点推给 ScottPlot 控件（点数未变则跳过）；
//        2. 按宿主滚动区视口高度自适应设置工位卡片高度，换屏幕分辨率时保持占满一屏。
//        业务逻辑一律在 VM/状态机，视图不做判定；主页也不再承载手动操作（已迁至设备
//        调试页），因此本文件无任何鼠标手势处理器。
// ============================================================================

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AppFramework.Core.Internationalization;
using AppFramework.Module;
using AppFramework.Module.ServoPress.UI.ViewModels;

namespace AppFramework.Module.ServoPress.UI.Views
{
    /// <summary>
    /// ServoPressStationView.xaml 的交互逻辑（伺服压机自定义工位主页）。
    /// 由宿主 HomeView 的 ContentControl 经隐式 DataTemplate 实例化，
    /// DataContext（<c>ServoPressStationViewModel</c>）由模板注入。
    /// </summary>
    public partial class ServoPressStationView : System.Windows.Controls.UserControl
    {
        private ServoPressStationViewModel? _viewModel;
        private ScrollViewer? _hostScrollViewer;
        private int _renderedPointCount = -1;

        /// <summary>构造：绑定 DataContext 切换与实时数据刷新</summary>
        public ServoPressStationView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachHostScrollViewer();
            ApplyAdaptiveHeight();
        }

        /// <summary>
        /// 主页卡片高度随宿主 ScrollViewer 视口自适应：不写死像素，换屏幕分辨率时
        /// 卡片始终占满一屏可见高度，内部左右区域与列表随剩余高度伸缩。
        /// </summary>
        private void AttachHostScrollViewer()
        {
            if (_hostScrollViewer is not null)
            {
                return;
            }

            DependencyObject? current = VisualTreeHelper.GetParent(this);
            while (current is not null)
            {
                if (current is ScrollViewer viewer)
                {
                    _hostScrollViewer = viewer;
                    viewer.SizeChanged += OnHostScrollViewerSizeChanged;
                    return;
                }

                current = VisualTreeHelper.GetParent(current);
            }
        }

        private void DetachHostScrollViewer()
        {
            if (_hostScrollViewer is not null)
            {
                _hostScrollViewer.SizeChanged -= OnHostScrollViewerSizeChanged;
                _hostScrollViewer = null;
            }
        }

        private void OnHostScrollViewerSizeChanged(object sender, SizeChangedEventArgs e) => ApplyAdaptiveHeight();

        private void ApplyAdaptiveHeight()
        {
            // 宿主 ScrollViewer 开了 CanContentScroll，ViewportHeight 以条目为单位而非像素，
            // 统一用实际渲染高度扣除边框/内边距换算像素视口，避免误把卡片高度算成 0。
            double viewportHeight = _hostScrollViewer is null ? 0 : _hostScrollViewer.ActualHeight
                - _hostScrollViewer.BorderThickness.Top - _hostScrollViewer.BorderThickness.Bottom
                - _hostScrollViewer.Padding.Top - _hostScrollViewer.Padding.Bottom;
            if (!(viewportHeight > 0))
            {
                return;
            }

            // 分组展示时工位卡片外还有分组边框/标题，按固定预留量扣除，避免卡片比视口更高
            double groupOverhead = 0;
            for (DependencyObject? current = VisualTreeHelper.GetParent(this);
                 current is not null && !ReferenceEquals(current, _hostScrollViewer);
                 current = VisualTreeHelper.GetParent(current))
            {
                if (current is Border)
                {
                    groupOverhead = 44;
                    break;
                }
            }

            double available = viewportHeight - groupOverhead
                - RootCard.Margin.Top - RootCard.Margin.Bottom;
            if (available > 0)
            {
                RootCard.Height = available;
            }
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_viewModel is not null)
            {
                _viewModel.LiveDataUpdated -= OnLiveDataUpdated;
            }

            _viewModel = DataContext as ServoPressStationViewModel;
            _renderedPointCount = -1;

            if (_viewModel is not null)
            {
                _viewModel.LiveDataUpdated += OnLiveDataUpdated;
                OnLiveDataUpdated(this, EventArgs.Empty);
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            DetachHostScrollViewer();
            RootCard.Height = double.NaN;

            if (_viewModel is not null)
            {
                _viewModel.LiveDataUpdated -= OnLiveDataUpdated;
                _viewModel = null;
            }
        }

        /// <summary>
        /// 实时曲线刷新：VM 每 200ms 触发一次，本处只在点数变化时重画
        /// （RTU 慢档 500ms 才有点增长，200ms 重复重画纯属浪费）。
        /// </summary>
        private void OnLiveDataUpdated(object? sender, EventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            IReadOnlyList<LiveCurveSnapshot> curves = _viewModel.GetLiveCurves();
            if (curves.Count == 0)
            {
                if (_renderedPointCount != 0)
                {
                    _renderedPointCount = 0;
                    Chart.ClearCurves();
                }

                return;
            }

            LiveCurveSnapshot curve = curves[0];
            if (curve.X.Length == _renderedPointCount)
            {
                return;
            }

            _renderedPointCount = curve.X.Length;
            string label = string.IsNullOrEmpty(curve.LabelKey)
                ? curve.Key
                : LanguageManager.Instance[curve.LabelKey];
            Chart.SetCurve(curve.Key, curve.X, curve.Y, curve.ColorHex, label);
        }
    }
}
