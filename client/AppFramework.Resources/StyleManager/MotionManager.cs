using System.Windows;

namespace AppFramework.Resources.StyleManager
{
    /// <summary>
    /// 全局动画开关（低配机型优化）：对外提供统一档位的故事板时长，关闭时全部归零 ——
    /// 界面里的动画当帧落到终态，过渡效果消失但布局、结果与功能指示（加载圈/进度条）都不受影响。
    /// 时长档位与 Themes/AntMotion.xaml 的时长规范表一一对应：
    ///   fast 0.1s、mid 0.15s、局部定值 0.2s、slow 0.25s，另加刷新图标旋转反馈 0.5s。
    ///
    /// 为什么是静态成员、而不是像 FontSizeManager 那样单例绑定：
    /// 样式/模板一旦封印(seal)会冻结其中的 Storyboard，而冻结不允许时间线里残留 Binding
    /// （探针实测：绑定时长在 Measure 阶段抛 InvalidOperationException「无法冻结此 Storyboard 时间线树」），
    /// 所以 XAML 侧只能以 {x:Static} 在解析期取到具体值。
    ///
    /// 由此带来的生效时机差异（设置页需向使用者说明）：
    ///   · 代码动画（页面切换容器、崩溃弹窗淡入淡出、搜索高亮淡入淡出）与轻提示退场：即时；
    ///   · 页面级 XAML 里的故事板：随控件实例化重新解析，切到新打开的页面即生效；
    ///   · App.xaml 合并的样式库：切换时由 App 原位重挂这些字典，之后新解析的元素取新值，
    ///     已经画在屏幕上的元素保持原状（不会中途改动画）。
    /// </summary>
    public static class MotionManager
    {
        private static readonly TimeSpan FastTime = TimeSpan.FromSeconds(0.1);
        private static readonly TimeSpan MidTime = TimeSpan.FromSeconds(0.15);
        private static readonly TimeSpan LocalTime = TimeSpan.FromSeconds(0.2);
        private static readonly TimeSpan SlowTime = TimeSpan.FromSeconds(0.25);
        private static readonly TimeSpan SpinTime = TimeSpan.FromSeconds(0.5);

        /// <summary>
        /// 归零用的时长常量。System.Windows.Duration 没有 Duration.Zero（只有 Automatic/StartTime），
        /// 而 Automatic 会退化成「跟随父 Storyboard」而非零长，必须显式构造。
        /// </summary>
        private static readonly Duration ZeroDuration = new(TimeSpan.Zero);

        private static bool _enabled = true;

        /// <summary>
        /// 开关翻转事件（App 侧订阅，用于原位重挂含动画的样式字典）
        /// </summary>
        public static event EventHandler? EnabledChanged;

        /// <summary>
        /// 是否播放动画：用户设置项「动画效果」与系统「关闭所有动画」总闸共同决定
        /// </summary>
        public static bool ShouldAnimate => _enabled && SystemParameters.ClientAreaAnimation;

        /// <summary>悬停退出、微反馈（去 hover、淡出）</summary>
        public static Duration FastDuration => ShouldAnimate ? new Duration(FastTime) : ZeroDuration;

        /// <summary>悬停进入、下拉入场、开关/勾选切换</summary>
        public static Duration MidDuration => ShouldAnimate ? new Duration(MidTime) : ZeroDuration;

        /// <summary>局部定值：页签/对话框内容淡入、墨条滑动、轻提示入场</summary>
        public static Duration LocalDuration => ShouldAnimate ? new Duration(LocalTime) : ZeroDuration;

        /// <summary>页面切换、侧栏折叠/抽屉、轻提示退场</summary>
        public static Duration SlowDuration => ShouldAnimate ? new Duration(SlowTime) : ZeroDuration;

        /// <summary>刷新图标一整圈旋转的反馈时长</summary>
        public static Duration SpinDuration => ShouldAnimate ? new Duration(SpinTime) : ZeroDuration;

        /// <summary>
        /// slow 档的 TimeSpan 版本：供与故事板时长逐字配对的代码计时器使用
        /// （关闭动画时返回 Zero，退场动画不播了，移除条目的等待也必须跟着清零）
        /// </summary>
        public static TimeSpan SlowTimeSpan => ShouldAnimate ? SlowTime : TimeSpan.Zero;

        /// <summary>
        /// 局部定值档的 TimeSpan 版本：供代码里自建动画/定时器使用（同 <see cref="SlowTimeSpan"/> 的配对理由），
        /// 浮层开合容器 OverlayTransitionHost 即用它保证时长与页面级 XAML 故事板一致
        /// </summary>
        public static TimeSpan LocalTimeSpan => ShouldAnimate ? LocalTime : TimeSpan.Zero;

        /// <summary>
        /// 设置开关（值未变化时不发事件，避免重挂字典被无谓触发）
        /// </summary>
        public static void SetAnimationsEnabled(bool value)
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            EnabledChanged?.Invoke(null, EventArgs.Empty);
        }
    }
}
