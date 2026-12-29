// ============================================================================
//  文件：ServoPressStationView.xaml.cs
//  说明：伺服压机自定义工位主页的后台代码，只负责把主页 VM 每 200ms 产出的曲线原始点
//        推给 ScottPlot 控件（点数未变则跳过）。卡片高度由宿主 HomeView 统一按视口自适应，
//        业务逻辑一律在 VM/状态机，视图不做判定；主页也不再承载手动操作（已迁至设备
//        调试页），因此本文件无任何鼠标手势处理器。
// ============================================================================

using System.Windows;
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
        private int _renderedPointCount = -1;

        /// <summary>构造：绑定 DataContext 切换与实时数据刷新</summary>
        public ServoPressStationView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Unloaded += OnUnloaded;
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

        /// <summary>步序/数据链表格行号：hc 内置 DataGridRowHeader 赋序号（与记录查询页同法，视图不承载业务判定）</summary>
        private void Table_LoadingRow(object sender, System.Windows.Controls.DataGridRowEventArgs e)
            => e.Row.Header = (e.Row.GetIndex() + 1).ToString();
    }
}
