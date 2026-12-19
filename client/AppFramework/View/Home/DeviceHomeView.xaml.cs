using System.Windows;
using AppFramework.ViewModels.Home;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Home
{
    /// <summary>
    /// DeviceHomeView.xaml 的交互逻辑
    /// </summary>
    public partial class DeviceHomeView : IViewFor<DeviceHomeViewModel>
    {
        private DeviceHomeViewModel? _viewModel;
        public DeviceHomeViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as DeviceHomeViewModel; }

        public DeviceHomeView(DeviceHomeViewModel deviceHomeViewModel)
        {
            InitializeComponent();
            ViewModel = deviceHomeViewModel;

            // G8-5：CardRows 为构造期即建、引用恒定的 get-only ObservableCollection（设备热增删/宽度变化经 CollectionChanged 增量刷新），
            // 按 HomeView/DeviceDebugView 同法在 ctor 内直接赋值 ItemsSource，避免 OneWayBind 在“单例宿主 + 后台事件填充”组合下的空白回归。
            // 保留在 XAML 的：FontSize/LanguageManager 的 x:Static 动态源、卡片 ItemTemplate 与配置/日志内层模板（均为 item 作用域）。
            CardsItemsControl.ItemsSource = deviceHomeViewModel.CardRows;
            CardScrollViewer.SizeChanged += (_, e) =>
                deviceHomeViewModel.SetCardColumns(e.NewSize.Width - SystemParameters.VerticalScrollBarWidth);

            this.WhenActivated(disposables =>
            {
                // IsEmpty 为显式 raise 的计算属性：有设备时显示卡片滚动区（inverse），无设备时显示空态提示。
                this.OneWayBind(ViewModel, vm => vm.IsEmpty, view => view.CardScrollViewer.Visibility,
                    value => value ? Visibility.Collapsed : Visibility.Visible)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsEmpty, view => view.EmptyStateBorder.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed)
                    .DisposeWith(disposables);
            });
        }
    }
}
