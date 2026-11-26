namespace AppFramework.Entity.Statistics
{
    /// <summary>
    /// 计数器表行：自重置时间以来、按班次维度累计的 OK/NG/N/A 计数（F9 / K2）。
    /// 与历史明细解耦——一行代表一个班次维度（共白/夜/合计 3 行），主键即 <see cref="StatisticsShiftKind"/>。
    /// </summary>
    public class StatisticsCounterRow
    {
        /// <summary>班次维度（主键）</summary>
        public StatisticsShiftKind ShiftKind { get; set; }

        /// <summary>合格品数量（OK）</summary>
        public int OkCount { get; set; }

        /// <summary>不合格品数量（NG）</summary>
        public int NgCount { get; set; }

        /// <summary>未判定数量（N/A）</summary>
        public int NaCount { get; set; }
    }
}
