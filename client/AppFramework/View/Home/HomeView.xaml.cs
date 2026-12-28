using System.Windows;
using System.Windows.Controls;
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
        private const double GroupBottomMargin = 6;

        /// <summary>扁平布局每行卡片最小高度（随视口高度均分，保证卡片随窗体高度伸缩）。</summary>
        public static readonly DependencyProperty FlatRowMinHeightProperty = DependencyProperty.Register(
            nameof(FlatRowMinHeight), typeof(double), typeof(HomeView), new PropertyMetadata(0d));

        /// <summary>分组布局每个分组最小高度（去掉分组上下外边距后的值，组内卡片随组高度伸缩）。</summary>
        public static readonly DependencyProperty GroupMinHeightProperty = DependencyProperty.Register(
            nameof(GroupMinHeight), typeof(double), typeof(HomeView), new PropertyMetadata(0d));

        private HomeViewModel? _viewModel;

        public double FlatRowMinHeight
        {
            get => (double)GetValue(FlatRowMinHeightProperty);
            set => SetValue(FlatRowMinHeightProperty, value);
        }

        public double GroupMinHeight
        {
            get => (double)GetValue(GroupMinHeightProperty);
            set => SetValue(GroupMinHeightProperty, value);
        }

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

            FlatScrollViewer.SizeChanged += (_, _) => UpdateAdaptiveHeights();
            GroupedScrollViewer.SizeChanged += (_, _) => UpdateAdaptiveHeights();
            homeViewModel.StationRows.CollectionChanged += (_, _) => UpdateAdaptiveHeights();
            homeViewModel.StationGroups.CollectionChanged += (_, _) => UpdateAdaptiveHeights();
            Loaded += (_, _) => UpdateAdaptiveHeights();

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

        /// <summary>
        /// 按滚动区可视高度均分每个工位行/分组的最小高度：ScrollViewer 以无限高度测量内容，
        /// 不设下限时卡片只按内容自然高度排布、增高窗口也不继续长高；设 MinHeight 后
        /// ContentControl / StationCard 垂直拉伸，卡片随窗体高度铺满；内容超高时仍由滚动条兜底。
        /// </summary>
        private void UpdateAdaptiveHeights()
        {
            if (ViewModel is not { } vm)
            {
                return;
            }

            double flatViewport = GetViewportHeight(FlatScrollViewer);
            int rowCount = vm.StationRows.Count;
            FlatRowMinHeight = rowCount > 0 && flatViewport > 0
                ? Math.Max(0, Math.Floor(flatViewport / rowCount))
                : 0;

            double groupedViewport = GetViewportHeight(GroupedScrollViewer);
            int groupCount = vm.StationGroups.Count;
            GroupMinHeight = groupCount > 0 && groupedViewport > 0
                ? Math.Max(0, Math.Floor(groupedViewport / groupCount) - GroupBottomMargin)
                : 0;
        }

        private static double GetViewportHeight(ScrollViewer viewer) =>
            viewer.ActualHeight - viewer.BorderThickness.Top - viewer.BorderThickness.Bottom
            - viewer.Padding.Top - viewer.Padding.Bottom;
    }
}
