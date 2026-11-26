using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 顶部提示的持有者：全程序唯一的提示集合，<see cref="Controls.AppToastHost"/> 只显示它，
    /// 超时与条数上限也在这里统一管（控件只负责呈现与动画，不掺调度逻辑）。
    ///
    /// 做成单例而不是注入服务：调用点（<see cref="ToastMessageChannel"/>）与显示点（宿主控件）
    /// 都在 XAML/code-behind 侧，拿不到容器作用域；且提示天然全局唯一，不存在第二份集合。
    /// </summary>
    public sealed class ToastCenter
    {
        /// <summary>同时在屏的最多条数：超出丢弃最旧一条，防止连环报错时提示堆满屏幕且内存只增不减</summary>
        private const int MaxVisibleCount = 5;

        /// <summary>Info / Success 停留时长</summary>
        private static readonly TimeSpan ShortShowDuration = TimeSpan.FromSeconds(3);

        /// <summary>Warning 停留时长</summary>
        private static readonly TimeSpan LongShowDuration = TimeSpan.FromSeconds(5);

        /// <summary>Error 停留时长：出错要看完原因、往往还要抄提示里的信息，比 Warning 再长一档（用户反馈 5s 不够）</summary>
        private static readonly TimeSpan ErrorShowDuration = TimeSpan.FromSeconds(8);

        /// <summary>
        /// 退场动画时长，必须与 AppToastHost 模板里退场 Storyboard 的 Duration 逐字对齐（同取 slow 档 250ms）。
        /// 走 MotionManager 而不写死：关掉「动画效果」后退场不播，移除条目的等待也必须跟着清零，
        /// 否则提示会在原位空挂 250ms（动画已经当帧到位，定时器还按原时长等）。
        /// </summary>
        private static TimeSpan ExitDuration => MotionManager.SlowTimeSpan;

        /// <summary>每条提示对应的自动消失定时器；移除时一并停掉，避免定时器持有条目</summary>
        private readonly Dictionary<ToastItem, DispatcherTimer> _timers = new();

        /// <summary>
        /// 到期但鼠标还停在卡片上、因此挂起等待移开的条目（计时不暂停：到期即停表，
        /// 只是把"开始退场"推到 MouseLeave，避免鼠标在提示上滑动时提示反复抽动）。
        /// </summary>
        private readonly HashSet<ToastItem> _pendingDismiss = new();

        private ToastCenter()
        {
        }

        public static ToastCenter Instance { get; } = new();

        /// <summary>当前在屏的提示（先进先出：新的排在下面，与阅读顺序一致）</summary>
        public ObservableCollection<ToastItem> Items { get; } = new();

        /// <summary>
        /// 是否有一个已加载的宿主控件在显示本集合（由 <see cref="Controls.AppToastHost"/> 在 Loaded/Unloaded 里维护）。
        /// 通道以此判定“顶部提示能不能看得见”：登录前、主窗未建、宿主被移除时返回 Growl 兜底，
        /// 绝不因为“控件还没ready”就把提示静默吞掉。
        /// </summary>
        public bool IsHostReady { get; set; }

        /// <summary>
        /// 追加一条提示。<see cref="AppMessage"/> 已统一 marshal 到 UI 线程，
        /// 这里再兜一次，防止有人绕过门面直接用本类。
        /// </summary>
        public void Show(AppMessageLevel level, string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            if (!Dispatcher.CurrentDispatcher.CheckAccess())
            {
                Application.Current?.Dispatcher.BeginInvoke(() => Show(level, message));
                return;
            }

            ToastItem item = new(level, message);
            Items.Add(item);
            TrimOverflow();
            StartAutoDismiss(item, level);
        }

        /// <summary>
        /// 开始退场：先置 <see cref="ToastItem.IsClosing"/> 让模板播完淡出上滑，动画时长后再真正移除。
        /// 重复调用无副作用（已处于退场态直接返回）。
        ///
        /// 为什么不等动画的 Completed 事件来移除：宿主控件未加载、条目已被折叠、系统在"减少动画"设置下
        /// 三种情况 Completed 永远不会触发，条目就会永久留在集合里 —— 提示类控件最不能有的毛病。
        /// 兜底定时器与动画共用一个时长常量，观感上等同于"动画播完即消失"。
        /// </summary>
        public void Dismiss(ToastItem item)
        {
            ArgumentNullException.ThrowIfNull(item);

            if (!Dispatcher.CurrentDispatcher.CheckAccess())
            {
                Application.Current?.Dispatcher.BeginInvoke(() => Dismiss(item));
                return;
            }

            if (item.IsClosing)
            {
                return;
            }

            item.IsClosing = true;
            _pendingDismiss.Remove(item);
            // 用户点关闭时自动消失定时器往往还在跑，不停掉它会一直持有本条目（字典是强引用）
            StopTimer(item);

            DispatcherTimer exitTimer = new() { Interval = ExitDuration + TimeSpan.FromMilliseconds(60) };
            exitTimer.Tick += (_, _) =>
            {
                exitTimer.Stop();
                Remove(item);
            };
            exitTimer.Start();
        }

        /// <summary>从集合里取走条目：由 <see cref="Dismiss"/> 的退场兜底定时器在动画时长后调用（也是溢出淘汰的终点）</summary>
        private void Remove(ToastItem item)
        {
            StopTimer(item);
            _pendingDismiss.Remove(item);
            Items.Remove(item);
        }

        /// <summary>
        /// 宿主报告鼠标进出某条提示。移开时若该条已到期挂起，立即走正常退场（带动画）。
        /// </summary>
        public void SetHover(ToastItem item, bool hovering)
        {
            ArgumentNullException.ThrowIfNull(item);

            if (!Dispatcher.CurrentDispatcher.CheckAccess())
            {
                Application.Current?.Dispatcher.BeginInvoke(() => SetHover(item, hovering));
                return;
            }

            item.IsHovered = hovering;
            if (!hovering && _pendingDismiss.Remove(item))
            {
                Dismiss(item);
            }
        }

        /// <summary>
        /// 宿主被卸载（切页/关窗）时调用：再不会有 MouseLeave 了，
        /// 故清掉全部悬停态并把挂起条目立即收走，否则条目会永久留在集合里。
        /// </summary>
        public void CancelHovering()
        {
            if (!Dispatcher.CurrentDispatcher.CheckAccess())
            {
                Application.Current?.Dispatcher.BeginInvoke(CancelHovering);
                return;
            }

            foreach (ToastItem item in Items.ToList())
            {
                item.IsHovered = false;
            }

            foreach (ToastItem item in _pendingDismiss.ToList())
            {
                _pendingDismiss.Remove(item);
                Dismiss(item);
            }
        }

        /// <summary>
        /// 溢出淘汰：只对新进的那几条走退场动画（与自动消失同一出口，保证"消失都有动画"）。
        /// 注意 Dismiss 是延时移除，不能写成 <c>while (Items.Count &gt; max) Dismiss(Items[0])</c>
        /// —— 那样 Items[0] 在动画期间不会变化，会反复对同一条调用（第二次起早退）而漏掉真正要淘汰的条目。
        /// </summary>
        private void TrimOverflow()
        {
            int overflow = Items.Count - MaxVisibleCount;
            if (overflow <= 0)
            {
                return;
            }

            foreach (ToastItem item in Items.Where(item => !item.IsClosing).Take(overflow).ToList())
            {
                Dismiss(item);
            }
        }

        private void StartAutoDismiss(ToastItem item, AppMessageLevel level)
        {
            DispatcherTimer timer = new()
            {
                Interval = GetShowDuration(level),
            };
            timer.Tick += (_, _) =>
            {
                // 计时不暂停：到期就停表；鼠标停在卡片上时只挂起，移开时才真正开始退场
                StopTimer(item);
                if (item.IsHovered)
                {
                    _pendingDismiss.Add(item);
                    return;
                }

                Dismiss(item);
            };
            _timers[item] = timer;
            timer.Start();
        }

        /// <summary>级别 → 停留时长： Error &gt; Warning &gt; Info/Success（三档常量集在一处，改时长只看这里）</summary>
        private static TimeSpan GetShowDuration(AppMessageLevel level) => level switch
        {
            AppMessageLevel.Error => ErrorShowDuration,
            AppMessageLevel.Warning => LongShowDuration,
            _ => ShortShowDuration,
        };

        private void StopTimer(ToastItem item)
        {
            if (_timers.TryGetValue(item, out DispatcherTimer? timer))
            {
                timer.Stop();
                _timers.Remove(item);
            }
        }
    }
}
