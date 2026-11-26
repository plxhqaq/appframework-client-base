using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AppFramework
{
    /// <summary>
    /// 启动闪屏宿主：<b>留在主线程 + 主 Dispatcher</b>，靠"阶段边界泵消息"解决启动过程看着死住的问题。
    ///
    /// 【为什么不用独立线程】上一版把 <see cref="SplashWindow"/> 放到独立 STA 线程 + 独立 Dispatcher，
    /// 实测启动即崩：窗口的 Show/Close 生命周期会把它登记/摘除到 <c>Application.Current</c>，
    /// 而 Application 是主线程拥有的 DispatcherObject，在别的线程上碰它就抛
    /// "调用线程无法访问此对象，因为另一个线程拥有该对象"（AppDomain 未处理异常、进程终止）。
    /// 窗口生命周期是 WPF 内部行为，躲不开，故彻底放弃跨线程宿主。
    ///
    /// 【现在的做法】每次 <see cref="Report"/> 追加阶段信息后泵一遍消息队列（<see cref="Pump"/>），
    /// 新阶段文本、步骤日志、进度插值都立刻上屏；闪屏自身的 50ms 计时器也在泵期间持续推进。
    /// 淡入淡出同样靠泵推进（动画时钟由渲染优先级驱动，主线程不泵就停在原地），
    /// 所以入场/退场都有可见的过渡，不是硬切。
    /// 单个长耗时同步调用（EF 建库、DI 构造主窗口）期间无法泵，那确实是该阶段自身的耗时——
    /// 界面上仍以"正在做什么 + 已用时 + 已完成阶段清单"给出可读反馈。
    ///
    /// 闪屏是非关键路径：创建失败就降级为"无闪屏继续启动"，绝不阻塞主流程；
    /// 所有泵等待都带超时上限，动画万一没推进也不会把启动挂住。
    /// </summary>
    public sealed class SplashScreen
    {
        /// <summary>入场/出场淡入淡出时长（ms）。做短：闪屏是过场，不是让用户盯着它等的东西。</summary>
        private const int FadeMs = 200;

        /// <summary>收尾时等进度条插值爬到 100% 的上限（ms）。70ms 帧、比例 0.18 + 保底 0.35 下，
        /// 从 88% 起约 9 拍（≈0.6s）收敛到位，留余量：宁可多等一拍把 100% 画完，
        /// 也不要进度条停在 9x% 就淡出（看上去像加载不完）。</summary>
        private const int FinishCapMs = 900;

        /// <summary>淡入淡出的额外保险时长（ms）：动画若被系统打断没走完，也不能无限等下去。</summary>
        private const int AnimationCapExtraMs = 300;

        private readonly SplashWindow? _window;

        private SplashScreen()
        {
            SplashWindow? window = null;
            try
            {
                window = new SplashWindow();
                // 入场淡入：先透明再 Show，避免"啪"地半路蹦出来（窗口有 AllowsTransparency，可直接动 Opacity）。
                window.Opacity = 0;
                window.Show();
                Fade(0, 1);
                // 收尾必须落回基值：动完后解除动画并把 Opacity 钉成 1，
                // 否则后续长时间阻塞期间动画不持有值，窗口会退回透明的基值 0（表现为闪屏"突然消失"）。
                ReleaseOpacityAnimation();
                window.Opacity = 1;
                _window = window;
            }
            catch
            {
                // 闪屏创建/动画失败：放弃闪屏，主流程照常启动（初始化日志仍会落盘）。
                if (window is not null)
                {
                    try { window.CloseSplash(); } catch { /* 降级路径，忽略收尾异常 */ }
                }
                _window = null;
            }
        }

        /// <summary>在主线程创建并显示闪屏（含入场淡入）。始终返回实例，内部失败自动降级。</summary>
        public static SplashScreen Show() => new();

        /// <summary>更新一个启动阶段：状态文本 + 目标总进度（0~1），随后泵一次消息让新状态立即上屏。</summary>
        public void Report(string status, double progress)
        {
            if (_window is null)
            {
                return;
            }

            _window.AppendStatus(status, progress);
            Pump();
        }

        /// <summary>
        /// 收摊：先把进度条真正跑到 100%（加载很快时不能停在半截就消失），再淡出关闭。
        /// 调用方须在主窗口已 Show 之后调用，本方法期间的泵消息正好让主窗口完成首帧绘制。
        /// </summary>
        public void Close()
        {
            if (_window is null)
            {
                return;
            }

            // 1) 等插值爬到目标（计时器在泵期间推进，约 0.4s；带超时上限，绝不挂住启动）。
            PumpUntil(() => _window.CurrentProgress >= 99.5, FinishCapMs);

            // 2) 淡出后再 Close，避免"闪屏瞬间被主窗口取代"的跳变。
            //    这里不解除透明度动画：基值是 1，解除会让窗口在关闭前多帧跳回不透明（一眼闪白）；
            //    带着 HoldEnd 的动画直接 Close 即可，窗口销毁后动画随之消失。
            Fade(1, 0);
            _window.CloseSplash();
        }

        /// <summary>起一段 Opacity 动画并泵到它走完（动画时钟靠泵消息推进，不泵就停在原地）。</summary>
        private void Fade(double from, double to)
        {
            if (_window is null)
            {
                return;
            }

            _window.BeginAnimation(Window.OpacityProperty, new DoubleAnimation(from, to, new Duration(TimeSpan.FromMilliseconds(FadeMs)))
            {
                // 走完就停终值，直到 ReleaseOpacityAnimation 交回基值管理
                FillBehavior = FillBehavior.HoldEnd,
            });

            // 判据取当前值：泵到动画推进到位即返回；超时必须兜底，不能让启动卡在这里。
            bool Done() => to > from ? _window.Opacity >= to - 0.01 : _window.Opacity <= to + 0.01;
            PumpUntil(Done, FadeMs + AnimationCapExtraMs);
        }

        private void ReleaseOpacityAnimation() => _window?.BeginAnimation(Window.OpacityProperty, null);

        /// <summary>
        /// 主线程"让出一次消息处理"：压一个 <see cref="DispatcherFrame"/>，直到投递的 Background 优先级操作出队，
        /// 意味着排在它前面的活儿（输入/布局/渲染/绑定，以及闪屏计时器的 Render 优先级 Tick）都跑完了再返回，
        /// 屏幕拿到最新画面。这就是经典的 WPF DoEvents 形状。
        /// 【重入说明】泵消息期间会处理挂起输入。阶段上报时主窗口尚未创建、闪屏不参与命中测试
        /// （XAML 里 IsHitTestVisible=False、Topmost、不进任务栏），不存在用户操作插进来重入启动流程的通路。
        /// </summary>
        private static void Pump()
        {
            DispatcherFrame frame = new();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Background, new DispatcherOperationCallback(ExitFrame), frame);
            Dispatcher.PushFrame(frame);
        }

        /// <summary>反复泵消息直到条件成立或超时；每次泵之间留一拍空档，让渲染线程把上一帧真的画出来。</summary>
        private static void PumpUntil(Func<bool> isDone, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!isDone() && sw.ElapsedMilliseconds < timeoutMs)
            {
                Pump();
                Thread.Sleep(10);
            }

            Pump();
        }

        private static object? ExitFrame(object frame)
        {
            ((DispatcherFrame)frame).Continue = false;
            return null;
        }
    }
}
