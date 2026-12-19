using System.Windows;
using AppFramework.ViewModels.Home;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Home
{
    /// <summary>
    /// HomeView.xaml 的交互逻辑
    /// </summary>
    public partial class HomeView : IViewFor<HomeViewModel>
    {
        private HomeViewModel? _viewModel;
        public HomeViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as HomeViewModel; }

        public HomeView(HomeViewModel homeViewModel)
        {
            InitializeComponent();
            ViewModel = homeViewModel;

            // G8-5：Stations 为构造期即定、引用恒定的 get-only ObservableCollection（内容经后台线程事件 RebuildStations 先 Clear+Add 填充），
            // 按 DeviceDebugView 同法在 ctor 内直接赋值 ItemsSource，避免 OneWayBind 在“单例宿主 + 后台事件填充”组合下的空白回归；
            // 仍无字符串绑定、编译期可查。两处 Visibility 绑定（计算属性、会整体换值）保留在 WhenActivated。
            StationsItemsControl.ItemsSource = homeViewModel.StationRows;
            StationGroupsItemsControl.ItemsSource = homeViewModel.StationGroups;

            // 保留在 XAML 的：FontSize/LanguageManager 的 x:Static 动态源、ItemsPanelTemplate 内的 StationColumns、
            // ItemTemplate 内的 Content={Binding}（当前项）——均非可从 code-behind 命名根元素的目标。
            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.IsStationCountMismatch, view => view.MismatchBanner.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HasNoStation, view => view.EmptyStateBanner.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsGrouped, view => view.GroupedScrollViewer.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsGrouped, view => view.FlatScrollViewer.Visibility,
                    value => value ? Visibility.Collapsed : Visibility.Visible)
                    .DisposeWith(disposables);
            });
        }
    }
}
