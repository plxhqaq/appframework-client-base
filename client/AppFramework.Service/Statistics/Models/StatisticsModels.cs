using System.Globalization;

namespace AppFramework.Service.Statistics.Models
{
    /// <summary>
    /// 单个统计桶（某班次或合计在指定时间范围内的 OK/NG/N/A 计数）。
    /// 产量 = OK + NG（N/A 为未判定，不计入产量）；良率 = OK / 产量。
    /// </summary>
    public sealed class StatsBucket
    {
        /// <summary>空桶（无数据）</summary>
        public static readonly StatsBucket Empty = new();

        /// <summary>合格品数量（OK）</summary>
        public int OkCount { get; init; }

        /// <summary>不合格品数量（NG）</summary>
        public int NgCount { get; init; }

        /// <summary>未判定数量（N/A）</summary>
        public int NaCount { get; init; }

        /// <summary>产量（OK + NG）</summary>
        public int Total => OkCount + NgCount;

        /// <summary>良率（0~1；无产量时为 0）</summary>
        public double YieldRate => Total == 0 ? 0d : (double)OkCount / Total;

        /// <summary>良率显示文本（如 97.5%；无产量时 "-"）</summary>
        public string YieldText => Total == 0
            ? "-"
            : (YieldRate * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    /// 每日统计（白班/夜班/合计三个桶）。
    /// 跨天夜班（如 20:00~次日 08:00）按班次开始日归属，保证一个班次的产量不被拆到两天。
    /// </summary>
    public sealed class DailyStatistics
    {
        /// <summary>统计日期（班次开始时间所在自然日）</summary>
        public DateTime Date { get; init; }

        /// <summary>白班统计</summary>
        public StatsBucket White { get; init; } = StatsBucket.Empty;

        /// <summary>夜班统计</summary>
        public StatsBucket Night { get; init; } = StatsBucket.Empty;

        /// <summary>当日合计（白班 + 夜班 + 其他时段）</summary>
        public StatsBucket All { get; init; } = StatsBucket.Empty;

        /// <summary>日期显示文本（MM-dd 星期）</summary>
        public string DateText => Date.ToString("MM-dd ddd", CultureInfo.CurrentCulture);
    }

    /// <summary>白夜班时间段设置</summary>
    public sealed class StatisticsShiftSetting
    {
        /// <summary>默认白班 08:00~20:00、夜班 20:00~次日 08:00</summary>
        public static StatisticsShiftSetting CreateDefault() => new();

        /// <summary>白班开始时间（默认 08:00）</summary>
        public TimeSpan WhiteStart { get; set; } = TimeSpan.FromHours(8);

        /// <summary>白班结束时间（默认 20:00）</summary>
        public TimeSpan WhiteEnd { get; set; } = TimeSpan.FromHours(20);

        /// <summary>夜班开始时间（默认 20:00）</summary>
        public TimeSpan NightStart { get; set; } = TimeSpan.FromHours(20);

        /// <summary>夜班结束时间（默认次日 08:00，跨天）</summary>
        public TimeSpan NightEnd { get; set; } = TimeSpan.FromHours(8);
    }

    /// <summary>统计数据快照（按当前内存记录计算出的不可变结果）</summary>
    public sealed class StatisticsSnapshot
    {
        /// <summary>计数统计开始时间（null = 全部历史）</summary>
        public DateTime? CounterStartTime { get; init; }

        /// <summary>快照生成时间</summary>
        public DateTime GeneratedAt { get; init; }

        /// <summary>计数统计（自统计开始时间以来）——白班</summary>
        public StatsBucket CounterWhite { get; init; } = StatsBucket.Empty;

        /// <summary>计数统计（自统计开始时间以来）——夜班</summary>
        public StatsBucket CounterNight { get; init; } = StatsBucket.Empty;

        /// <summary>计数统计（自统计开始时间以来）——合计</summary>
        public StatsBucket CounterAll { get; init; } = StatsBucket.Empty;

        /// <summary>近 7 天每日统计（顺序：今天 → 6 天前）</summary>
        public IReadOnlyList<DailyStatistics> Days { get; init; } = [];
    }

    /// <summary>
    /// 按模块维度的统计快照：某一测试类型（ModuleId）累计的 OK/NG/N-A 计数。
    /// 不可变 record，由 <see cref="IStatisticsService.GetModuleStatistics"/> 返回。
    /// </summary>
    public record ModuleStatisticsSnapshot(
        string ModuleId,
        int OkCount,
        int NgCount,
        int NaCount)
    {
        /// <summary>产量（OK + NG）</summary>
        public int Total => OkCount + NgCount;

        /// <summary>良率（0~1；无产量时 0）</summary>
        public double YieldRate => Total == 0 ? 0d : (double)OkCount / Total;

        /// <summary>良率显示文本（如 97.5%；无产量时 "-"）</summary>
        public string YieldText => Total == 0
            ? "-"
            : (YieldRate * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";
    }
}
