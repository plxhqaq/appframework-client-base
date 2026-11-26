namespace AppFramework.View.Home
{
    /// <summary>
    /// 设备功能窗口通用外壳：承载某硬件设备的功能页内容 VM（由各 .UI 工程的描述符产出），
    /// 靠隐式 DataTemplate 渲染为 View。非模态打开，Owner 由调用方设置；
    /// 关闭时若内容 VM 实现 <see cref="IDisposable"/> 则释放（停表、退订事件等）。
    /// </summary>
    public partial class DeviceFunctionWindow : AppFramework.UI.Controls.AntWindow
    {
        private readonly object? _content;

        // 初始自适应只在首帧应用一次，之后窗口转为 Manual 交由 WPF 标准拉伸/最大化
        private bool _initialFitApplied;

        /// <param name="deviceTitle">窗口标题（设备名 + 类型）</param>
        /// <param name="content">功能页内容 VM（隐式模板渲染目标，可空）</param>
        public DeviceFunctionWindow(string deviceTitle, object? content)
        {
            InitializeComponent();

            Title = deviceTitle;
            _content = content;
            PART_ContentHost.Content = content;

            // 置顶按钮已由 AntWindow 标题栏统一提供（模板内直接双向绑定 Window.Topmost）；
            // 本窗为独立顶层窗（调用方不设 Owner），默认不置顶，主窗可正常覆盖。
            Topmost = false;

            // 尺寸上限必须在 Show 之前（构造期）定好：WPF 的 CenterScreen 按“当时窗口尺寸”算位置，
            // 若拖到 SourceInitialized 再夹高度，位置已按未受限的内容尺寸算完（内容过高时 Top 为负），
            // 之后压高度不会重新居中，标题栏就留在屏幕外。提前夹好后交给 SystemParameters 工作区居中即可。
            System.Windows.Rect workArea = System.Windows.SystemParameters.WorkArea;
            MaxWidth = Math.Max(MinWidth, workArea.Width - 40);
            MaxHeight = Math.Max(MinHeight, workArea.Height - 40);

            Closed += OnClosedDisposeContent;
            ContentRendered += OnContentRenderedCommitManual;
        }

        /// <summary>
        /// 尺寸策略（稳定版）：先靠 SizeToContent=WidthAndHeight 完成一次内容自适应，首帧渲染后
        /// 立即提交为 Manual 并解除工作区上限——此后窗口是普通可自由拉伸/最大化的窗体，最大化走 WPF
        /// 标准逻辑真正铺满，从根上消除 SizeToContent 与 hc:Window 自定义最大化相互干涉导致的
        /// “最大化后窗体停在左上角、其余透明”的问题（旧做法在 StateChanged 里反复切换 SizeToContent
        /// 会与自定义窗体的最大化时序打架，仍偶发异常）。仅应用一次，避免影响用户后续手动缩放。
        /// 打开位置由 WPF 的 CenterScreen 负责，居中基准就是构造期夹好的尺寸，无需额外夹位置。
        /// </summary>
        private void OnContentRenderedCommitManual(object? sender, EventArgs e)
        {
            if (_initialFitApplied)
            {
                return;
            }

            _initialFitApplied = true;
            SizeToContent = System.Windows.SizeToContent.Manual;
            MaxWidth = double.PositiveInfinity;
            MaxHeight = double.PositiveInfinity;
        }

        private void OnClosedDisposeContent(object? sender, EventArgs e)
        {
            (_content as IDisposable)?.Dispose();
        }
    }
}
