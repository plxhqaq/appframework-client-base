using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using AppFramework.Module.HipotTest.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.HipotTest.UI.Views
{
    /// <summary>
    /// HipotTestDebugPanelView.xaml 的交互逻辑（绝缘耐压测试工位调试卡片）。
    /// 由宿主统一调试页经隐式 DataTemplate 实例化，DataContext 为
    /// <see cref="HipotTestDebugPanelViewModel"/>。回车转发自定义命令；
    /// 响应回显集合追加时自动滚动到底部。
    /// </summary>
    public partial class HipotTestDebugPanelView : System.Windows.Controls.UserControl
    {
        private HipotTestDebugPanelViewModel? _viewModel;

        public HipotTestDebugPanelView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        /// <summary>自定义命令输入框回车：执行发送（与发送按钮同一命令，输入非空才有效）</summary>
        private void OnCommandKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter && DataContext is HipotTestDebugPanelViewModel viewModel)
            {
                viewModel.SendCustomCommandCommand.Execute().Subscribe();
            }
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_viewModel is not null)
            {
                _viewModel.ResponseLines.CollectionChanged -= OnResponseLinesChanged;
            }

            _viewModel = DataContext as HipotTestDebugPanelViewModel;
            if (_viewModel is not null)
            {
                _viewModel.ResponseLines.CollectionChanged += OnResponseLinesChanged;
            }
        }

        /// <summary>响应回显追加/清空时滚动到底部（清空后 ScrollToEnd 无副作用）</summary>
        private void OnResponseLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
            => ResponseScroll.ScrollToEnd();
    }
}
