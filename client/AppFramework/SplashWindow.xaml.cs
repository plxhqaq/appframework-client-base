using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AppFramework.Core.AppInfo;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework
{
    /// <summary>
    /// 启动闪屏窗口。由 <see cref="SplashScreen"/> 在<b>主线程</b>承载（窗口生命周期不能跟其他线程碰
    /// Application，见该类注释）。
    /// 因留在主线程，应用级隐式样式会作用到本窗口控件——进度条已在 XAML 里用自包含模板隔离，
    /// 不取主题那个条内百分比。
    /// 阶段边界由宿主泵一次消息队列，本窗口的计时器与重绘在那个时窗里推进：进度平滑插值、计时跳动、步骤日志追加。
    ///
    /// 【与卡顿有关的事】启动期间主线程一直在跑同步初始化，本窗口能得到的屏幕时间只有宿主泵出的那些，
    /// 所以每一拍刷新都要算成本：阴影放在独立空 Border 上（见 XAML），本类只刷新内容层；
    /// 进度值与计时文字都按阈值限频，不做“每 tick 必重绘”。
    /// 所有方法均在主线程（=本窗口所属 Dispatcher）上被调用，直接操作 UI 控件是安全的。
    /// </summary>
    public partial class SplashWindow : Window
    {
        /// <summary>进度插值与计时的刷新周期（ms）。70ms ≈ 14fps，对一条进度条足够顺眼，
        /// 又比 50ms 少三分之一重绘——透明窗口里每一次重排都直接摊在启动主线程上。</summary>
        private const int TickMs = 70;

        /// <summary>「百分比 + 已用时」那行文字的刷新周期（ms）。改文字会引发布局重排，
        /// 250ms 一档既读得清秒数，又不会每秒抖二十次。</summary>
        private const int MetricMs = 250;

        /// <summary>进度值入库的最小可见步长：小于 0.2% 看不出，也不值得让指示条重排。</summary>
        private const double ValueEpsilon = 0.2;

        private readonly DispatcherTimer _timer;
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly Stopwatch _metricClock = Stopwatch.StartNew();

        /// <summary>步骤日志行的前景画刷：一次冻结、全程复用，避免每个阶段都新建一个。</summary>
        private static readonly System.Windows.Media.Brush LogForeground = FreezeLogBrush();

        // 目标进度（阶段边界由 Report 设定）与当前显示进度（每帧向目标平滑逼近）。
        private double _target;
        private double _shown;

        // 上一次真正写进进度条的值，用于跳过看不出变化的刷新。初值必须是可比较的有限数：
        // 设成 double.NaN 会让下面两个判据永远为假（NaN 参与任何比较都是 false），进度条一次都不会被写。
        private double _lastPainted = double.NegativeInfinity;

        /// <summary>
        /// 当前显示进度（0~100，插值后的值）。宿主据此判断“进度是否已真正爬到位”——
        /// 收摊前先等它走到 100 再淡出，避免加载快时进度条停在半截就消失。
        /// </summary>
        public double CurrentProgress => _shown;

        public SplashWindow()
        {
            InitializeComponent();

            // 版本信息取全局静态快照（App 构造函数已装配，含回退），无需服务定位。
            AppInfoSnapshot info = AppInfoStore.Current;
            TitleText.Text = info.ProductName;
            VersionText.Text = $"版本 {info.Version}    发布于 {info.UpdateTime}";

            // 低优先级帧：闪屏的刷新不能与主线程本就要做的初始化抢 Render 优先级。
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(TickMs),
            };
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private static System.Windows.Media.Brush FreezeLogBrush()
        {
            SolidColorBrush brush = new(System.Windows.Media.Color.FromRgb(0x5A, 0x5A, 0x6A));
            brush.Freeze();
            return brush;
        }

        private void OnTick(object? sender, EventArgs e)
        {
            // 向目标平滑逼近：剩余差距按比例 + 保底步长。保底值不能太小，否则最后那几个百分点
            // 永远爬不到位，收摊时只能靠超时截断（进度条停在 9x% 就淡出）。
            if (_shown < _target)
            {
                double gap = _target - _shown;
                _shown += Math.Min(gap * 0.18 + 0.35, gap);
            }

            // 阈值入库：变化看不出时不写 Value（进度只增不减，所以用有符号差）；
            // 但到达目标的那一拍必须写，否则收尾时进度条会差一截停在旧值上。
            if (_shown - _lastPainted >= ValueEpsilon || (_shown >= _target && _lastPainted < _target))
            {
                Determinate.Value = _shown;
                _lastPainted = _shown;
            }

            // 百分比只画在这一行：进度条本体已在 XAML 里用了自包含模板（不再由主题往条内注入居中百分比，
            // 6px 高的条带也装不下完整数字），所以这里给完整的“百分比 + 已用时”文字描述。
            if (_metricClock.ElapsedMilliseconds >= MetricMs)
            {
                _metricClock.Restart();
                MetricText.Text = $"{Math.Round(_shown):0}%    已用时 {_elapsed.Elapsed.TotalSeconds:0.0}s";
            }
        }

        /// <summary>
        /// 更新一个启动阶段：设置当前状态文本、目标总进度（0~1，只增不减），并追加一行带时间戳的步骤日志。
        /// </summary>
        public void AppendStatus(string status, double progress)
        {
            StatusText.Text = status;
            double targetPercent = Math.Clamp(progress * 100.0, 0.0, 100.0);
            if (targetPercent > _target)
            {
                _target = targetPercent;
            }

            LogPanel.Children.Add(new TextBlock
            {
                Text = $"{DateTime.Now:HH:mm:ss}    {status}",
                FontSize = 11.5,
                Foreground = LogForeground,
                Margin = new Thickness(0, 0, 0, 3),
                TextWrapping = TextWrapping.Wrap,
            });

            // 追加后滚动到底部，让最新步骤始终可见。
            // 这里刻意不调 UpdateLayout：它会强制整棵可视树同步测量+排列，是本窗口最贵的一拍；
            // ScrollToEnd 自己会按需拿到最新 extent。
            LogScroll.ScrollToEnd();
        }

        /// <summary>
        /// 无边框闪屏支持拖动：按住卡片任意空白处移动窗口。
        /// DragMove 会跑嵌套消息循环，拖动期间启动流程暂停，松手后继续（可接受）。
        /// </summary>
        private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
            {
                return;
            }

            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // 左键已抬起等竞态：忽略
            }
        }

        /// <summary>兜底退出按钮是否已点到「待确认」态（两段式，防误触）。</summary>
        private bool _quitArmed;

        /// <summary>
        /// 兜底退出：启动流程卡死（消息循环还活着但不再推进）时让操作员手动结束进程。
        /// 第一次点击只是武装，再点一次才真退；关不掉就强退——这条路径的意义就是「无论如何都能走」。
        /// </summary>
        private void OnQuitButtonClick(object sender, RoutedEventArgs e)
        {
            if (!_quitArmed)
            {
                _quitArmed = true;
                QuitButton.Content = "再次点击强制退出";
                return;
            }

            // 先立旗再收摊：启动续体在 Dispatcher 关闭后仍会继续跑并抛异常，
            // 没有这个标记就会走崩溃提示并退化成「应用启动失败」报警窗。
            App.ForceExitRequested = true;
            AppLogger.Warn("闪屏强制退出：已请求收摊，启动期异常不再弹窗。", "Splash", category: LogCategory.System);

            try
            {
                System.Windows.Application.Current?.Shutdown(1);
            }
            catch
            {
                // 卡死状态下 Shutdown 本身可能抛：下面超时强杀兜底
            }

            // 收摊请求可能被卡住的启动续体吞掉：3 秒后进程仍在就直接强杀（跳过 OnExit，
            // 单实例互斥体由下一个实例按 AbandonedMutex 口径接管）。
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                Environment.Exit(1);
            });
        }

        /// <summary>
        /// 关闭闪屏并停止计时（由主线程经 <see cref="SplashScreen"/> 编组调用）。
        /// </summary>
        public void CloseSplash()
        {
            _timer.Stop();
            Close();
        }
    }
}
