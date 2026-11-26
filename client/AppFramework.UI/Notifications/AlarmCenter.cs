using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 右下角硬件报警的持有者：全程序唯一的报警集合，<see cref="Controls.AlarmToastHost"/> 只显示它，
    /// 去重、计时与上限都在此统一管（宿主控件只负责呈现与动画，不掺调度逻辑）。
    ///
    /// 与顶部提示的 <see cref="ToastCenter"/> 三点差异：
    /// 1）按 <see cref="AlarmItem.Key"/> 去重 —— 同一条报警再次触发只重置既有项计时、不新增
    ///    （电平型报警在故障保持期间每轮重报，正是靠这条去重把卡片续留在屏上而不堆叠）；
    /// 2）两档都走自动消失计时，只是停留时长不同（Error 比 Warning 更久），Error 另给「确认」按钮；
    /// 3）报警条件清除时 <see cref="Clear"/> 收掉该 Key 的卡片（故障留痕由检测层 AppLogger 日志承担，不再由卡片承担）。
    ///
    /// 做成单例而非注入服务：检测服务在 Orchestration 层，经宿主层桥接后调用本类，
    /// 报警天然全局唯一，不存在第二份集合。
    /// </summary>
    public sealed class AlarmCenter
    {
        /// <summary>
        /// 同时在屏的最多条数：超出优先淘汰最早的 Warning 档，
        /// Error 档不被静默丢弃（仍溢出才淘汰最早的 Error 档，保证不会无限堆叠）。
        /// 卡片已改紧凑（标题栏降低、MinHeight 缩小），上限从 3 提到 5：
        /// 常见工作集（多工位电平报警 + 扫码/落盘回执）不再触发淘汰，从根上消除“第 4 张起不断关闭重开”的闪烁。
        /// </summary>
        private const int MaxVisibleCount = 5;

        /// <summary>Warning 自动消失时长（比顶部 Warning 略长，报警要看清是哪台设备）</summary>
        private static readonly TimeSpan WarningShowDuration = TimeSpan.FromSeconds(6);

        /// <summary>Error 自动消失时长（停留更久；故障保持期间由检测层重报不断续期）</summary>
        private static readonly TimeSpan ErrorShowDuration = TimeSpan.FromSeconds(15);

        /// <summary>
        /// 退场动画时长，须与 AlarmToastHost 模板退场 Storyboard 的 Duration 同源（直读 MotionManager.SlowTimeSpan）：
        /// 关掉「动画效果」后移除等待也随之清零，否则卡片会空挂一段。
        /// </summary>
        private static TimeSpan ExitDuration => MotionManager.SlowTimeSpan;

        /// <summary>每条可自动消失报警的计时器；移除时一并停掉，避免定时器强引用条目</summary>
        private readonly Dictionary<AlarmItem, DispatcherTimer> _timers = new();

        private AlarmCenter()
        {
        }

        public static AlarmCenter Instance { get; } = new();

        /// <summary>当前在屏的报警（先进先出：新项排在底部、贴近右下角）</summary>
        public ObservableCollection<AlarmItem> Items { get; } = new();

        /// <summary>是否存在已加载的宿主在显示本集合（由 AlarmToastHost 在 Loaded/Unloaded 维护）</summary>
        public bool IsHostReady { get; set; }

        /// <summary>
        /// 上报一条报警（任意线程可调，内部 marshal 到 UI 线程）。
        /// 同 Key 已存在且未退场时：无条件重置计时（续期）、不新增。
        /// </summary>
        /// <param name="key">去重主键（建议 工位名 + 报警标识，保证多工位不误并）</param>
        /// <param name="level">级别（映射自 HwAlarmLevel）</param>
        /// <param name="stationName">报警所属工位（标题栏显示）</param>
        /// <param name="message">展示文本</param>
        /// <param name="showAckButton">是否显示「确认」按钮（Error=true）</param>
        /// <param name="sticky">true=不自动关闭（仅由确认/关闭叉移除，用于落盘失败等需人工处理的回执）</param>
        public void Raise(string key, AppMessageLevel level, string stationName, string message, bool showAckButton, bool sticky = false, TimeSpan? hold = null, bool copyable = false)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            // 必须用 UI 线程的 Dispatcher（Application.Current.Dispatcher）判归属并编组：
            // Dispatcher.CurrentDispatcher 返回的是“调用线程自己的”调度器，在后台轮询线程上 CheckAccess 恒为 true，
            // 会让本方法误判已在 UI 线程而直接改集合 → NotSupportedException（检测服务就是从后台线程直接调进来）。
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => Raise(key, level, stationName, message, showAckButton, sticky, hold, copyable), DispatcherPriority.Normal);
                return;
            }

            AlarmItem? existing = Items.FirstOrDefault(x => !x.IsClosing && x.Key == key);
            if (existing is not null)
            {
                // 同 Key 去重：正文/级别有变则就地更新（卡片始终等于最后一次权威判定），再无条件重置计时。
                // 电平型报警故障保持期间每轮重报都会走到这里，卡片因此持续续留；故障消失后不再重报，则按档位时长自动收。
                // 绑定型属性可写，PropertyChanged 会直接刷到已在屏的卡片上（不重建条目，避免闪烁）。
                existing.Message = message;
                existing.Level = level;
                existing.StationName = stationName;
                StartAutoDismiss(existing);
                return;
            }

            // 去重护栏：若同 Key 的卡片已在退场（因淘汰刚被 Dismiss），本轮不再新增重复卡片。
            // 旧代码用 !IsClosing 过滤会跳过正在退场的同键卡片→新建重复→Items 再度越界→再淘汰→级联闪烁。
            // 让正在退场的这张自然收完即可（下轮若仍在报且已移除，才会重新新增），从源头消除重复卡片风暴。
            if (Items.Any(x => x.IsClosing && x.Key == key))
            {
                return;
            }

            AlarmItem item = new(key, level, stationName, message, showAckButton, sticky, hold, copyable);
            Items.Add(item);
            TrimOverflow();
            StartAutoDismiss(item);
        }

        /// <summary>
        /// 报警条件清除：收掉该 Key 未退场的卡片（两档均收 —— 故障已消失即无驻留理由，
        /// 留痕口径已移交检测层日志）。
        /// </summary>
        public void Clear(string key)
        {
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => Clear(key), DispatcherPriority.Normal);
                return;
            }

            foreach (AlarmItem item in Items.Where(x => !x.IsClosing && x.Key == key).ToList())
            {
                Dismiss(item);
            }
        }

        /// <summary>
        /// 开始退场：先置 <see cref="AlarmItem.IsClosing"/> 让模板播完淡出，动画时长后再真正移除。
        /// 重复调用无副作用（已处于退场态直接返回）。
        /// </summary>
        public void Dismiss(AlarmItem item)
        {
            ArgumentNullException.ThrowIfNull(item);

            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => Dismiss(item), DispatcherPriority.Normal);
                return;
            }

            if (item.IsClosing)
            {
                return;
            }

            item.IsClosing = true;
            StopTimer(item);

            DispatcherTimer exitTimer = new() { Interval = ExitDuration + TimeSpan.FromMilliseconds(60) };
            exitTimer.Tick += (_, _) =>
            {
                exitTimer.Stop();
                Remove(item);
            };
            exitTimer.Start();
        }

        private void Remove(AlarmItem item)
        {
            StopTimer(item);
            Items.Remove(item);
        }

        /// <summary>
        /// 溢出淘汰：淘汰优先级为「非粘滞 → 粘滞」，同级内再「先 Warning（无确认）→ 后 Error（有确认）」，
        /// 各自按进入顺序（最早先出）。落盘失败类长期驻留的粘滞卡片因此不会把彼此挤掉；
        /// 若已全为粘滞 Error，仍会淘汰最早者以保证不无限堆叠。
        /// Dismiss 是延时移除，不能对 Items[0] 反复调用（动画期间它不变，会漏淘汰真正要收的项）。
        /// </summary>
        private void TrimOverflow()
        {
            int overflow = Items.Count - MaxVisibleCount;
            if (overflow <= 0)
            {
                return;
            }

            // 排序键：(Sticky, ShowAckButton) 皆 false 者最先淘汰；false<true 天然满足分层
            List<AlarmItem> evictable = Items
                .Where(x => !x.IsClosing)
                .OrderBy(x => x.Sticky)
                .ThenBy(x => x.ShowAckButton)
                .Take(overflow)
                .ToList();

            foreach (AlarmItem item in evictable)
            {
                Dismiss(item);
            }
        }

        /// <summary>按等级挂/续自动消失计时（Error 停留更久）；自定义 HoldDuration 优先；粘滞卡片不起计时，仅由确认/关闭移除</summary>
        private void StartAutoDismiss(AlarmItem item)
        {
            StopTimer(item);

            if (item.Sticky)
            {
                return;
            }

            TimeSpan interval = item.HoldDuration ?? (item.ShowAckButton ? ErrorShowDuration : WarningShowDuration);
            DispatcherTimer timer = new() { Interval = interval };
            timer.Tick += (_, _) => Dismiss(item);
            _timers[item] = timer;
            timer.Start();
        }

        private void StopTimer(AlarmItem item)
        {
            if (_timers.TryGetValue(item, out DispatcherTimer? timer))
            {
                timer.Stop();
                _timers.Remove(item);
            }
        }
    }
}
