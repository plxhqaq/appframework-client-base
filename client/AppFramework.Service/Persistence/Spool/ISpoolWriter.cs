using AppFramework.Entity.History;

namespace AppFramework.Service.Persistence.Spool
{
    /// <summary>
    /// 落库失败兜底 Spool 写入接口。当数据库入库失败时，将完整记录序列化到本地 spool 文件，
    /// 由后台重试服务在数据库恢复后自动补传。
    /// </summary>
    public interface ISpoolWriter
    {
        /// <summary>
        /// 将失败的入库数据写入 spool 文件。不抛异常（最坏情况仅丢失兜底数据，不影响主流程）。
        /// </summary>
        Task WriteAsync(HistoryRecord record, HistoryRecordData? data, CancellationToken cancellationToken = default);
    }
}
