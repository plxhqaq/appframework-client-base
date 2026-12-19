using AppFramework.ViewModels.Device;
using ReactiveUI;

namespace AppFramework.View.Device
{
    /// <summary>
    /// DeviceDebugView.xaml 的交互逻辑。
    /// 页面加载/卸载启停宿主统一页的 200ms 限流实时刷新（转发到各模块贡献的工位卡片）；
    /// 卡片内部的事件处理（点动按下/松开、系数提交等）由各模块卡片 UserControl 自持。
    /// </summary>
    public partial class DeviceDebugView : IViewFor<DeviceDebugViewModel>
    {
        private DeviceDebugViewModel? _viewModel;
        public DeviceDebugViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as DeviceDebugViewModel; }

        public DeviceDebugView(DeviceDebugViewModel deviceDebugViewModel)
        {
            InitializeComponent();

            ViewModel = deviceDebugViewModel;

            // G8-5：Panels 为构造期即创建、终生不替换的 ObservableCollection 引用（内容靠 CollectionChanged 增量刷新），
            // 直接赋值 ItemsSource 即可，无需响应式绑定；相较 OneWayBind 不依赖视图激活时机，避免设备调试页空白回归。
            // 保留 XAML：`FontSize`/标题的 x:Static 动态源，以及 ItemsPanelTemplate 内 `StationColumns`（模板作用域、非可命名根元素）。
            StationItemsControl.ItemsSource = deviceDebugViewModel.PanelRows;

            // 页面加载/卸载：启停 200ms 限流实时刷新
            Loaded += (_, _) => ViewModel?.StartRealtime();
            Unloaded += (_, _) => ViewModel?.StopRealtime();
        }
    }
}
