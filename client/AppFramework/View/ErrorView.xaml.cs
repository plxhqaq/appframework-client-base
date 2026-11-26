using AppFramework.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View
{
    /// <summary>
    /// ErrorView.xaml 的交互逻辑
    /// </summary>
    public partial class ErrorView : IViewFor<ErrorViewModel>
    {
        private ErrorViewModel? _viewModel;
        public ErrorViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as ErrorViewModel; }

        public ErrorView(Exception ex, string pageName = "", Action<string>? navigateToPage = null)
        {
            InitializeComponent();
            ViewModel = new ErrorViewModel(ex, pageName, navigateToPage);

            // G8-5：把根 DataContext 作用域的 VM 绑定（标题/消息/详情文本 + 两个命令）迁到强类型。
            // 保留 XAML：各 x:Static LanguageManager.Instance[..] 动态源；以及标题处把 LanguageManager 前缀
            // 与 OriginalPageName 混在一处的 MultiBinding（Mixed scope，不宜整体搬进 code-behind）。
            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.ErrorTitle, view => view.ErrorTitleTextBlock.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ErrorMessage, view => view.ErrorMessageTextBlock.Text)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ErrorDetails, view => view.ErrorDetailsTextBox.Text)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ReturnToHomeCommand, view => view.BackToHomeButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ReloadPageCommand, view => view.ReloadButton)
                    .DisposeWith(disposables);
            });
        }
    }
}
