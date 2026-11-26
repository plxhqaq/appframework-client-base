using System.Windows;
using System.Windows.Input;
using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Setting
{
    /// <summary>
    /// DocumentReaderWindow.xaml 的交互逻辑（ST-14 文档阅读窗）。
    /// <para>
    /// 与其它 AntWindow 弹窗同构（<c>HistoryLogWindow</c> 范式）：<see cref="IViewFor{T}"/> 显式接 DataContext，
    /// 绑定一律走代码侧，XAML 里只留 x:Static 本地化资源与右键菜单的 CommandTarget，
    /// 这样静态检查（check-xaml-bindings）能确认视图根节点不隐式依赖 DataContext。
    /// </para>
    /// <para>
    /// 本窗由 <see cref="DocumentReaderLauncher"/> 非模态打开并单实例复用：视图模型由启动器在首次开窗时
    /// 从容器解析后挂上（窗口本身是 AddTransient、VM 是 AddSingleton，二者生命周期靠启动器对齐）。
    /// </para>
    /// </summary>
    public partial class DocumentReaderWindow : AppFramework.UI.Controls.AntWindow, IViewFor<DocumentReaderViewModel?>
    {
        private DocumentReaderViewModel? _viewModel;

        public DocumentReaderViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }

        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as DocumentReaderViewModel; }

        public DocumentReaderWindow()
        {
            InitializeComponent();

            // 关窗即把正文从阅读器上摘下来。窗是按次新开的（AddTransient）而 VM 是进程级单例：
            // 不摘的话，VM 上那份 FlowDocument 会一直被本窗的 FlowDocumentScrollViewer 攥着
            // （一份 FlowDocument 同时只能属于一个阅读器），下一扇窗激活时正文绑定把它推给新阅读器
            // 就会抛「文档已属于另一个 FlowDocumentScrollViewer」。启动器开新窗时已先清掉 VM 的引用，
            // 这里是这份归属关系真正的释放点 —— 阅读器关窗就自己松手，两处各管一头。
            Closed += (_, _) => Reader.Document = null;

            this.WhenActivated(disposables =>
            {
                // 正文：null 时阅读器留空，由占位文案顶上（占位与遮罩都用 bool→Visibility 的 lambda 口径，
                // 与 DocumentsView 原内嵌阅读区同一写法，不额外拉转换器实例）
                this.OneWayBind(ViewModel, vm => vm.Document, view => view.Reader.Document).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HasDocument, view => view.ReaderPlaceholderTextBlock.Visibility,
                    value => value ? Visibility.Collapsed : Visibility.Visible).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsBusy, view => view.BusyOverlay.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);

                // 卡头与动作
                this.OneWayBind(ViewModel, vm => vm.Title, view => view.CurrentTitleTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Hint, view => view.CurrentHintTextBlock.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.OpenWithSystemCommand, view => view.OpenWithSystemButton).DisposeWith(disposables);
            });
        }

        /// <summary>
        /// 屏蔽阅读区的自带查找：CanExecute=false 使 ApplicationCommands.Find 整体失效
        /// （工具栏查找按钮自动禁用、Ctrl+F 不再执行）。
        /// 原因：已有全局搜索，自带搜索框/查找栏与应用程序风格不统一（沿用原内嵌阅读区的口径）。
        /// </summary>
        private void Find_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = false;

        /// <summary>预览区获得焦点时吞掉 Ctrl+F，确保不弹出自带查找栏（与上面命令失效双保险）。</summary>
        private void Reader_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
            }
        }
    }
}
