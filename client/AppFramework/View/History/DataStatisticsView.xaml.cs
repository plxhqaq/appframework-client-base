using AppFramework.ViewModels.History;
using ReactiveUI;

namespace AppFramework.View.History
{
    /// <summary>
    /// DataStatisticsView.xaml 的交互逻辑
    /// </summary>
    public partial class DataStatisticsView : IViewFor<DataStatisticsViewModel>
    {
        private DataStatisticsViewModel? _viewModel;
        public DataStatisticsViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as DataStatisticsViewModel; }

        public DataStatisticsView(DataStatisticsViewModel dataStatisticsViewModel)
        {
            InitializeComponent();
            ViewModel = dataStatisticsViewModel;
        }

        /// <summary>每日明细表行头显示序号（参考历史记录页）</summary>
        private void DailyGrid_LoadingRow(object sender, System.Windows.Controls.DataGridRowEventArgs e)
        {
            e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        }
    }
}
