using AppFramework.ViewModels.Archive;
using ReactiveUI;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 可复用自定义表达式编辑窗口（对标老程序 EditCalculateView 的功能面）。
    /// 由 <see cref="ExpressionEditorLauncher"/> 模态打开，确定后启动器读取 <see cref="ResultText"/> 回填。
    /// 基类取 <c>AppFramework.UI.Controls.AntWindow</c>（与 <see cref="RangeEditorWindow"/> 同款），避开 GlowWindow 光晕附属窗口。
    /// 绑定一律走 XAML（DataContext = ViewModel），不在代码后台用 OneWayBind 赋 ItemsSource，规避集合恒引用坑。
    /// </summary>
    public partial class ExpressionEditorWindow : AppFramework.UI.Controls.AntWindow, IViewFor<ExpressionEditorViewModel>
    {
        private ExpressionEditorViewModel? _viewModel;

        public ExpressionEditorViewModel? ViewModel
        {
            get => _viewModel;
            set
            {
                _viewModel = value;
                DataContext = value;
                if (value is not null)
                {
                    value.CloseAction = () => Close();
                }
            }
        }

        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as ExpressionEditorViewModel; }

        /// <summary>编辑结果文本（未确定时也无副作用，调用方以返回值为准）</summary>
        public string ResultText => ViewModel?.ResultText ?? string.Empty;

        /// <summary>确定后的已定义变量集合（Custom 模式宿主据此写回变量映射行；Auto 模式为空）</summary>
        public IReadOnlyList<ExpressionEditorVariable> ResultVariables => ViewModel?.ResultVariables ?? [];

        public ExpressionEditorWindow()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 以给定请求初始化文本与变量表并模态编辑。
        /// </summary>
        /// <returns>true = 用户点确定；false = 取消或关窗</returns>
        public bool Edit(ExpressionEditorRequest request)
        {
            ExpressionEditorViewModel viewModel = new(request);
            // 光标处插入：把文本框当前 CaretIndex 交给 VM 的插入逻辑
            viewModel.GetCaretIndex = () => ExpressionTextBox.CaretIndex;
            ViewModel = viewModel;
            ShowDialog();
            return viewModel.Confirmed;
        }
    }
}
