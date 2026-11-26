using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Setting
{
    /// <summary>
    /// DocumentsView.xaml 的交互逻辑（ST-14 客户端文档页，单列卡片流）。
    /// 与其它 Setting 页同构：<see cref="IViewFor{T}"/> 显式接 DataContext。
    /// 每次载入刷新本地副本列表（同步/手工清理目录后回到真相），在线时顺手取一次服务端清单。
    /// </summary>
    public partial class DocumentsView : IViewFor<DocumentsViewModel>
    {
        private DocumentsViewModel? _viewModel;
        public DocumentsViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as DocumentsViewModel; }

        public DocumentsView(DocumentsViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            // 根 DataContext 作用域绑定（工具条命令/双向按钮态、状态行、页签选中、两份列表）迁到强类型。
            // 保留 XAML：各 x:Static LanguageManager.Instance[..] 动态源；状态行里与本地化标签 Run 同段的
            //   {Binding ServerStateText} 内联 Run（混合作用域、Run.Text 默认 TwoWay 风险高、价值低，同 ErrorView 先例保留）；
            //   ListBox ItemTemplate/ItemContainerStyle 内的行项绑定与 AncestorType 回找 VM 的查看命令；空列表提示的 Style DataTrigger。
            // 阅读区已独立成 DocumentReaderWindow，本页不再有正文/标题/遮罩绑定。
            this.WhenActivated(disposables =>
            {
                // 本地页签卡片一：同步/刷新清单/打开目录（同步与刷新都用页面的 StatusText 复述结果）
                this.BindCommand(ViewModel, vm => vm.SyncCommand, view => view.SyncButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.SyncState, view => view.SyncButton.SaveButtonState).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.LoadManifestCommand, view => view.LoadManifestButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ManifestState, view => view.LoadManifestButton.SaveButtonState).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenFolderCommand, view => view.OpenFolderButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.StatusText, view => view.SyncStatusTextBlock.Text).DisposeWith(disposables);

                // 服务端页签：清单获取卡（刷新动作 + 最近一次结果）与底部功能栏共用同一个 StatusText
                this.BindCommand(ViewModel, vm => vm.LoadManifestCommand, view => view.ReloadManifestButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ManifestState, view => view.ReloadManifestButton.SaveButtonState).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.StatusText, view => view.ManifestStatusTextBlock.Text).DisposeWith(disposables);

                // 页签选中 + 本地/服务端两份列表
                this.Bind(ViewModel, vm => vm.SelectedTab, view => view.MainTabControl.SelectedIndex).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LocalDocs, view => view.LocalDocsListBox.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ServerDocs, view => view.ServerDocsListBox.ItemsSource).DisposeWith(disposables);
            });

            Loaded += (_, _) => ViewModel?.Refresh();
        }
    }
}
