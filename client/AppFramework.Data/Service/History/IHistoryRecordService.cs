using AppFramework.Data.Service.Base;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;

namespace AppFramework.Data.Service.History
{
    public interface IHistoryRecordService
    {
        /// <summary>
        /// 分页查询历史记录信息
        /// </summary>
        /// <param name="current"></param>
        /// <param name="pageSize"></param>
        /// <param name="serialNumber"></param>
        /// <param name="result"></param>
        /// <param name="workStationNumber"></param>
        /// <param name="archiveName"></param>
        /// <param name="resultLevel"></param>
        /// <param name="startTime"></param>
        /// <param name="endTime"></param>
        /// <returns></returns>
        Task<ServiceOperateResult<PaginatedList<HistoryRecord>>> QueryPagedHistoryRecordsAsync(int current, int pageSize, string? serialNumber, ResultType? result, string? workStationNumber, string? archiveName, string? resultLevel, DateTime? startTime, DateTime? endTime, string? moduleId = null, string? operatorName = null);

        /// <summary>
        /// 查询历史记录信息
        /// </summary>
        /// <param name="serialNumber"></param>
        /// <param name="result"></param>
        /// <param name="workStationNumber"></param>
        /// <param name="archiveName"></param>
        /// <param name="resultLevel"></param>
        /// <param name="startTime"></param>
        /// <param name="endTime"></param>
        /// <returns></returns>
        Task<ServiceOperateResult<List<HistoryRecord>>> QueryHistoryRecordsAsync(string? serialNumber, ResultType? result, string? workStationNumber, string? archiveName, string? resultLevel, DateTime? startTime, DateTime? endTime, string? moduleId = null, string? operatorName = null);

        /// <summary>
        /// 批量插入历史记录信息
        /// </summary>
        /// <param name="historyRecord"></param>
        /// <returns></returns>
        ServiceOperateResult<int> InsertHistoryRecords(List<HistoryRecord> historyRecords);

        /// <summary>
        /// 原子插入一条历史记录及其持久化数据（两次 Add 后单次 SaveChanges，同一事务提交）
        /// </summary>
        /// <param name="record">历史记录</param>
        /// <param name="data">持久化数据</param>
        /// <returns>受影响行数</returns>
        Task<ServiceOperateResult<int>> InsertHistoryRecordWithDataAsync(HistoryRecord record, HistoryRecordData data);

        /// <summary>
        /// 查询单条历史记录的持久化数据，无数据时返回 null
        /// </summary>
        /// <param name="historyRecordId">历史记录ID</param>
        /// <returns>持久化数据或 null</returns>
        Task<ServiceOperateResult<HistoryRecordData?>> GetHistoryRecordDataAsync(Guid historyRecordId);

        /// <summary>
        /// 查询指定历史记录 ID 集合中已存在持久化数据的 ID 列表
        /// </summary>
        /// <param name="ids">待检查的历史记录ID集合</param>
        /// <returns>已有持久化数据的ID列表</returns>
        Task<ServiceOperateResult<List<Guid>>> GetHistoryRecordDataIdsAsync(IReadOnlyCollection<Guid> ids);

        /// <summary>
        /// 统计历史记录数量：全量（主表/载荷表）与按时间、结果过滤后的匹配数量
        /// </summary>
        /// <param name="before">截止时间（仅统计 RecordTime 早于该时间的记录）；为 null 表示不按时间过滤</param>
        /// <param name="result">结果过滤；为 null 表示不按结果过滤</param>
        /// <returns>数量统计结果</returns>
        Task<ServiceOperateResult<HistoryRecordCountInfo>> CountByFilterAsync(DateTime? before, ResultType? result, CancellationToken cancellationToken = default);

        /// <summary>
        /// 查询符合条件的记录 ID 列表（轻量，仅取主键）。用于清理前的预览与统计同步
        /// </summary>
        /// <param name="before">截止时间；为 null 表示不按时间过滤</param>
        /// <param name="result">结果过滤；为 null 表示不按结果过滤</param>
        /// <returns>匹配的记录 ID 列表</returns>
        Task<ServiceOperateResult<List<Guid>>> QueryIdsByFilterAsync(DateTime? before, ResultType? result, CancellationToken cancellationToken = default);

        /// <summary>
        /// 按条件删除历史记录及其载荷数据（同一事务，数据库端删除不加载实体，规避大字段整行加载）
        /// </summary>
        /// <param name="before">截止时间（删除 RecordTime 早于该时间的记录），必填以防误删全部</param>
        /// <param name="result">结果过滤；为 null 表示不按结果过滤</param>
        /// <returns>实际删除的主表记录行数</returns>
        Task<ServiceOperateResult<int>> DeleteByFilterAsync(DateTime before, ResultType? result, CancellationToken cancellationToken = default);

        /// <summary>
        /// 统计某码在某模块、指定时间窗内的测试次数与最新一条结果（重测限制闸口用；序列号为精确等值匹配）
        /// </summary>
        /// <param name="serialNumber">码/序列号</param>
        /// <param name="moduleId">测试模块标识</param>
        /// <param name="since">窗口起点（含），统计 RecordTime 不早于该时间的记录</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>窗口统计结果</returns>
        Task<ServiceOperateResult<RetestWindowSnapshot>> GetRetestWindowSnapshotAsync(string serialNumber, string moduleId, DateTime since, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取已有记录中不重复的 ModuleId 列表（供筛选下拉）
        /// </summary>
        Task<IReadOnlyList<string>> GetDistinctModuleIdsAsync(CancellationToken ct = default);

        /// <summary>
        /// 获取已有记录中不重复的 OperatorName 列表（供筛选下拉）
        /// </summary>
        Task<IReadOnlyList<string>> GetDistinctOperatorNamesAsync(CancellationToken ct = default);
    }
}
