namespace AppFramework.Entity.Statistics
{
    /// <summary>
    /// 统计桶所属的班次维度。持久化到「计数器表 / 日桶表」的 ShiftKind 列。
    /// White/Night 为按班次配置命中的桶；All 为「命中白班或夜班或未命中班次」的全部记录合计
    /// （一条记录总是计入 All，命中班次时再额外计入 White 或 Night，二者互斥）。
    /// </summary>
    public enum StatisticsShiftKind
    {
        /// <summary>白班</summary>
        White = 0,

        /// <summary>夜班</summary>
        Night = 1,

        /// <summary>合计（= 白 + 夜 + 未落班次）</summary>
        All = 2
    }
}
