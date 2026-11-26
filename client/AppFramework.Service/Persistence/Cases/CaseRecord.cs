namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 识别出的一条明细数据（一个运行目录）。
    /// 测试信息全部取自被导入的数据本身，避免导出结果与源数据不一致。
    /// </summary>
    /// <param name="CaseDirectory">该条明细的运行目录（绝对路径）</param>
    /// <param name="SerialNumber">产品序列号</param>
    /// <param name="RecordTime">测试完成时间</param>
    /// <param name="StationNumber">工位号（1 起）</param>
    /// <param name="ArchiveName">档案名（优先取当前数据链所在档案名；为空才按扫描路径第一级目录兜底）</param>
    /// <param name="HasTestInfoFromFile">序列号/时间是否确实来自源数据的汇总 CSV（false = 走了兜底推断）</param>
    public sealed record CaseRecord(
        string CaseDirectory,
        string SerialNumber,
        DateTime RecordTime,
        int StationNumber,
        string? ArchiveName,
        bool HasTestInfoFromFile);

    /// <summary>
    /// 目录扫描结果。
    /// </summary>
    /// <param name="Cases">识别出的明细数据（按时间升序、同时间按序列号升序）</param>
    /// <param name="Warnings">扫描过程中的非致命问题（已本地化键名 + 参数）</param>
    public sealed record CaseScanResult(IReadOnlyList<CaseRecord> Cases, IReadOnlyList<string> Warnings)
    {
        /// <summary>空结果（无扫描）</summary>
        public static CaseScanResult Empty { get; } = new([], []);
    }
}
