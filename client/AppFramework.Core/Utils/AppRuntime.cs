using AppFramework.Core.Internationalization;

namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 应用运行时长（状态栏左下角）的单一事实源：运行起点 + 按量级自动格式化的文案口径。
    /// <para>
    /// 背景（两处时长不一致）：状态栏用 <c>MainViewModel</c> 构造时的 <c>DateTime.Now</c> 作起点，
    /// 版本与更新页用 <c>Process.GetCurrentProcess().StartTime</c>（进程创建时刻，早于托管启动、
    /// 且含 JIT/配置加载耗时），两个口径算出的文本必然不同。现统一为本类的 <see cref="StartedAt"/>，
    /// 格式化也只保留这一套键（<c>MW_RunDur_*</c>），保证逐字符一致。
    /// </para>
    /// <para>
    /// 起点取「首次访问时刻」：状态栏 <c>MainViewModel</c> 在构造时即调用 <see cref="FormatElapsed"/>，
    /// 因此该值实际等于主窗（状态栏）创建时刻——正是左下角显示的口径；晚于它才被访问的页面读到同一值。
    /// </para>
    /// </summary>
    public static class AppRuntime
    {
        private static readonly Lazy<DateTime> _startedAt = new(() => DateTime.Now);

        /// <summary>运行起点（本地时间，首次访问时固化，此后只读）。</summary>
        public static DateTime StartedAt => _startedAt.Value;

        /// <summary>
        /// 格式化运行时长：按量级降档显示「天+小时 / 小时+分钟 / 分钟+秒 / 秒」四档之一。
        /// 负值（系统时间被回拨）按 0 处理，不让状态栏显示负时长。
        /// </summary>
        public static string FormatElapsed(TimeSpan elapsed)
        {
            if (elapsed < TimeSpan.Zero)
            {
                elapsed = TimeSpan.Zero;
            }

            if (elapsed.TotalDays >= 1)
            {
                return string.Format(LanguageManager.Instance["MW_RunDur_DayHour"], (int)elapsed.TotalDays, elapsed.Hours);
            }
            if (elapsed.TotalHours >= 1)
            {
                return string.Format(LanguageManager.Instance["MW_RunDur_HourMinute"], (int)elapsed.TotalHours, elapsed.Minutes);
            }
            if (elapsed.TotalMinutes >= 1)
            {
                return string.Format(LanguageManager.Instance["MW_RunDur_MinuteSecond"], elapsed.Minutes, elapsed.Seconds);
            }
            return string.Format(LanguageManager.Instance["MW_RunDur_Second"], elapsed.Seconds);
        }
    }
}
