using System.Windows;
using AppFramework.Hardware.DataAcquisition.FY072.UI.ViewModels;

namespace AppFramework.Hardware.DataAcquisition.FY072.UI.Views
{
    /// <summary>
    /// FY072 采集盒自定义功能页视图。波形（力-位移）经 ScottPlot 控件命令式绘制：
    /// 代码后置订阅内容 VM 的 CurveInvalidated 事件，拉取 CurveX/CurveY 刷新图表。
    /// </summary>
    public partial class Fy072DeviceWindowView : System.Windows.Controls.UserControl
    {
        private const string CurveKey = "ForceDisplacement";

        /// <summary>曲线固定颜色：避免图表控件缺省自动配色在每 ~80ms
        /// 重绘（先移除再新增 Scatter）时随色板计数递增而“颜色一直在变”。</summary>
        private const string CurveColorHex = "#1677FF";

        private Fy072DeviceWindowViewModel? _viewModel;

        public Fy072DeviceWindowView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += (_, _) => Redraw();
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is Fy072DeviceWindowViewModel oldVm)
            {
                oldVm.CurveInvalidated -= OnCurveInvalidated;
            }

            _viewModel = e.NewValue as Fy072DeviceWindowViewModel;
            if (_viewModel is not null)
            {
                _viewModel.CurveInvalidated += OnCurveInvalidated;
            }
        }

        private void OnCurveInvalidated(object? sender, System.EventArgs e) => Redraw();

        private void Redraw()
        {
            if (_viewModel is null)
            {
                return;
            }

            double[] xs = _viewModel.CurveX;
            if (xs.Length == 0)
            {
                Chart.ClearCurves();
                Chart.QueueRender();
                return;
            }

            Chart.SetCurve(CurveKey, xs, _viewModel.CurveY, CurveColorHex);
            Chart.QueueRender();
        }
    }
}
