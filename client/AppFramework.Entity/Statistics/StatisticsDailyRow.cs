namespace AppFramework.Entity.Statistics
{
    /// <summary>
    /// 日桶表行：某一「班次开始日 × 班次维度」的 OK/NG/N/A 计数（近 7 天趋势的数据源，F9）。
    /// 复合主键 = (BucketDate, ShiftKind)。跨天夜班按班次开始日归入 <see cref="BucketDate"/>，
    /// 与旧内存算法的每日归属一致。快照只读取当前 7 天窗口内的日期。
    /// </summary>
    public class StatisticsDailyRow
    {
        /// <summary>班次开始日（时间部分恒为 00:00，主键之一）</summary>
        public DateTime BucketDate { get; set; }

        /// <summary>班次维度（主键之一）</summary>
        public StatisticsShiftKind ShiftKind { get; set; }

        /// <summary>合格品数量（OK）</summary>
        public int OkCount { get; set; }

        /// <summary>不合格品数量（NG）</summary>
        public int NgCount { get; set; }

        /// <summary>未判定数量（N/A）</summary>
        public int NaCount { get; set; }
    }
}
