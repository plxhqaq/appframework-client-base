namespace AppFramework.Data.Service.History
{
    /// <summary>
    /// 历史记录数量统计结果：全量与条件匹配数量（主表/载荷表分列）。
    /// </summary>
    public class HistoryRecordCountInfo
    {
        /// <summary>
        /// 主表记录总数（全量）
        /// </summary>
        public int TotalRecords { get; set; }

        /// <summary>
        /// 载荷数据行总数（全量，含 PayloadJson 与截图 BLOB）
        /// </summary>
        public int TotalDatas { get; set; }

        /// <summary>
        /// 符合清理条件的记录数（主表）
        /// </summary>
        public int MatchingRecords { get; set; }

        /// <summary>
        /// 符合清理条件的载荷数据行数
        /// </summary>
        public int MatchingDatas { get; set; }
    }
}
