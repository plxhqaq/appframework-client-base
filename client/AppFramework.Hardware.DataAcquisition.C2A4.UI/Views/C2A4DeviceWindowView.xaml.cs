using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using AppFramework.Hardware.DataAcquisition.C2A4.UI.ViewModels;

namespace AppFramework.Hardware.DataAcquisition.C2A4.UI.Views
{
    /// <summary>
    /// C2A4 采集卡自定义功能页视图。6 通道曲线经 ScottPlot 控件命令式绘制：
    /// 代码后置订阅内容 VM 的 CurveInvalidated 事件与各通道项 IsVisible 变更，拉取数据刷新显隐。
    /// </summary>
    public partial class C2A4DeviceWindowView : System.Windows.Controls.UserControl
    {
        private C2A4DeviceWindowViewModel? _viewModel;
        private bool _subscribedItemEvents;

        public C2A4DeviceWindowView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += (_, _) => Redraw();
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is C2A4DeviceWindowViewModel oldVm)
            {
                oldVm.CurveInvalidated -= OnCurveInvalidated;
                UnhookItemEvents(oldVm);
            }

            _viewModel = e.NewValue as C2A4DeviceWindowViewModel;
            if (_viewModel is not null)
            {
                _viewModel.CurveInvalidated += OnCurveInvalidated;
            }

            Redraw();
        }

        private void OnCurveInvalidated(object? sender, System.EventArgs e) => Redraw();

        /// <summary>把 VM 的曲线数据推给图表控件：逐通道设曲线 + 依当前显隐状态显示/隐藏。</summary>
        private void Redraw()
        {
            if (_viewModel is null)
            {
                return;
            }

            EnsureItemEventsHooked();

            double[] xs = _viewModel.CurveX;
            if (xs.Length == 0)
            {
                Chart.ClearCurves();
                Chart.QueueRender();
                return;
            }

            foreach (C2A4ChannelItem item in _viewModel.Channels)
            {
                double[] ys = _viewModel.GetCurveValues(item.Index);
                Chart.SetCurve(item.ChannelId, xs, ys, item.ColorHex, item.Title);
                Chart.SetCurveVisible(item.ChannelId, item.IsVisible);
            }

            Chart.QueueRender();
        }

        private void EnsureItemEventsHooked()
        {
            if (_subscribedItemEvents || _viewModel is null)
            {
                return;
            }

            foreach (C2A4ChannelItem item in _viewModel.Channels)
            {
                item.PropertyChanged += OnItemPropertyChanged;
            }

            _viewModel.Channels.CollectionChanged += OnChannelsCollectionChanged;
            _subscribedItemEvents = true;
        }

        private void UnhookItemEvents(C2A4DeviceWindowViewModel vm)
        {
            if (!_subscribedItemEvents)
            {
                return;
            }

            foreach (C2A4ChannelItem item in vm.Channels)
            {
                item.PropertyChanged -= OnItemPropertyChanged;
            }

            vm.Channels.CollectionChanged -= OnChannelsCollectionChanged;
            _subscribedItemEvents = false;
        }

        private void OnChannelsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems is not null)
            {
                foreach (C2A4ChannelItem item in e.NewItems)
                {
                    item.PropertyChanged += OnItemPropertyChanged;
                }
            }

            if (e.OldItems is not null)
            {
                foreach (C2A4ChannelItem item in e.OldItems)
                {
                    item.PropertyChanged -= OnItemPropertyChanged;
                }
            }
        }

        /// <summary>右侧开关即时显隐：仅切换对应曲线可见性并触发重绘，避免整帧重设。</summary>
        private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is C2A4ChannelItem item && e.PropertyName == nameof(C2A4ChannelItem.IsVisible))
            {
                Chart.SetCurveVisible(item.ChannelId, item.IsVisible);
                Chart.QueueRender();
            }
        }
    }
}
