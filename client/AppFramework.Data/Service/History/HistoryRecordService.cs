using AppFramework.Data.Abstractions;
using AppFramework.Data.Service.Base;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.Service.History
{
    /// <summary>
    /// 历史记录服务。
    /// 每次操作通过 <see cref="IUnitOfWorkFactory"/> 取得独立的工作单元，用完即释放，
    /// 因此本服务可以安全地注册为单例并被多线程调用。
    /// </summary>
    public class HistoryRecordService : IHistoryRecordService
    {
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IAsyncQueryExecutor _queryExecutor;

        public HistoryRecordService(IUnitOfWorkFactory unitOfWorkFactory, IAsyncQueryExecutor queryExecutor)
        {
            _unitOfWorkFactory = unitOfWorkFactory ?? throw new ArgumentNullException(nameof(unitOfWorkFactory));
            _queryExecutor = queryExecutor ?? throw new ArgumentNullException(nameof(queryExecutor));
        }

        /// <inheritdoc />
        public ServiceOperateResult<int> InsertHistoryRecords(List<HistoryRecord> historyRecords)
        {
            ArgumentNullException.ThrowIfNull(historyRecords);

            try
            {
                int affected = _unitOfWorkFactory.Execute(unitOfWork =>
                {
                    unitOfWork.Repository<HistoryRecord>().AddRange(historyRecords);
                    return unitOfWork.SaveChanges();
                });
                return ServiceOperateResult<int>.Success(affected);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<int>> InsertHistoryRecordWithDataAsync(HistoryRecord record, HistoryRecordData data)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentNullException.ThrowIfNull(data);

            try
            {
                // 主键约定：数据行与历史行共用同一 ID；调用方未显式设置时在此兜底补齐
                if (record.HistoryRecordId == Guid.Empty)
                {
                    record.HistoryRecordId = Guid.NewGuid();
                }
                if (data.HistoryRecordId == Guid.Empty)
                {
                    data.HistoryRecordId = record.HistoryRecordId;
                }

                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                unitOfWork.Repository<HistoryRecord>().Add(record);
                unitOfWork.Repository<HistoryRecordData>().Add(data);
                // 单次 SaveChanges 在同一个隐式事务中提交两张表，保证原子性
                int affected = await unitOfWork.SaveChangesAsync().ConfigureAwait(false);
                return ServiceOperateResult<int>.Success(affected);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<HistoryRecordData?>> GetHistoryRecordDataAsync(Guid historyRecordId)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                HistoryRecordData? data = await _queryExecutor
                    .FirstOrDefaultAsync(unitOfWork.Query<HistoryRecordData>().Where(item => item.HistoryRecordId == historyRecordId))
                    .ConfigureAwait(false);
                return ServiceOperateResult<HistoryRecordData?>.Success(data);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<HistoryRecordData?>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<List<Guid>>> GetHistoryRecordDataIdsAsync(IReadOnlyCollection<Guid> ids)
        {
            ArgumentNullException.ThrowIfNull(ids);

            try
            {
                if (ids.Count == 0)
                {
                    return ServiceOperateResult<List<Guid>>.Success([]);
                }

                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                List<Guid> idList = [.. ids];
                List<Guid> existing = await _queryExecutor
                    .ToListAsync(unitOfWork.Query<HistoryRecordData>()
                        .Where(item => idList.Contains(item.HistoryRecordId))
                        .Select(item => item.HistoryRecordId))
                    .ConfigureAwait(false);
                return ServiceOperateResult<List<Guid>>.Success(existing);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<List<Guid>>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<HistoryRecordCountInfo>> CountByFilterAsync(DateTime? before, ResultType? result, CancellationToken cancellationToken = default)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();

                int totalRecords = await _queryExecutor
                    .CountAsync(unitOfWork.Query<HistoryRecord>(), cancellationToken)
                    .ConfigureAwait(false);
                int totalDatas = await _queryExecutor
                    .CountAsync(unitOfWork.Query<HistoryRecordData>(), cancellationToken)
                    .ConfigureAwait(false);

                IQueryable<HistoryRecord> matched = ApplyCleanFilter(unitOfWork.Query<HistoryRecord>(), before, result);
                int matchingRecords = await _queryExecutor
                    .CountAsync(matched, cancellationToken)
                    .ConfigureAwait(false);
                // 载荷行数经同 ID 子查询统计，EF 翻译为 IN (SELECT ...)，不实际加载主表行
                int matchingDatas = await _queryExecutor
                    .CountAsync(
                        unitOfWork.Query<HistoryRecordData>().Where(
                            data => matched.Select(record => record.HistoryRecordId).Contains(data.HistoryRecordId)),
                        cancellationToken)
                    .ConfigureAwait(false);

                HistoryRecordCountInfo info = new()
                {
                    TotalRecords = totalRecords,
                    TotalDatas = totalDatas,
                    MatchingRecords = matchingRecords,
                    MatchingDatas = matchingDatas,
                };
                return ServiceOperateResult<HistoryRecordCountInfo>.Success(info);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<HistoryRecordCountInfo>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<List<Guid>>> QueryIdsByFilterAsync(DateTime? before, ResultType? result, CancellationToken cancellationToken = default)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IQueryable<HistoryRecord> matched = ApplyCleanFilter(unitOfWork.Query<HistoryRecord>(), before, result);
                List<Guid> ids = await _queryExecutor
                    .ToListAsync(matched.Select(record => record.HistoryRecordId), cancellationToken)
                    .ConfigureAwait(false);
                return ServiceOperateResult<List<Guid>>.Success(ids);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<List<Guid>>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<int>> DeleteByFilterAsync(DateTime before, ResultType? result, CancellationToken cancellationToken = default)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                using IDatabaseTransaction transaction = await unitOfWork.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

                // 载荷表存有 PayloadJson 与截图 BLOB，必须数据库端删除（不加载实体）：
                // 先删载荷（经同 ID 子查询定位），此时主表行尚未删除，子查询仍有效
                IQueryable<HistoryRecord> matched = ApplyCleanFilter(unitOfWork.Query<HistoryRecord>(), before, result);
                await unitOfWork.ExecuteDeleteAsync<HistoryRecordData>(
                    data => matched.Select(record => record.HistoryRecordId).Contains(data.HistoryRecordId),
                    cancellationToken).ConfigureAwait(false);

                // result 分支提取非空局部变量：避免表达式树内访问可空类型 .Value 导致参数提取异常
                int deleted;
                if (result.HasValue)
                {
                    ResultType resultValue = result.Value;
                    deleted = await unitOfWork.ExecuteDeleteAsync<HistoryRecord>(
                        record => record.RecordTime < before && record.Result == resultValue,
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    deleted = await unitOfWork.ExecuteDeleteAsync<HistoryRecord>(
                        record => record.RecordTime < before,
                        cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ServiceOperateResult<int>.Success(deleted);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<List<HistoryRecord>>> QueryHistoryRecordsAsync(
            string? serialNumber,
            ResultType? outcome,
            string? workStationNumber,
            string? archiveName,
            string? resultLevel,
            DateTime? startTime,
            DateTime? endTime,
            string? moduleId = null,
            string? operatorName = null)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IQueryable<HistoryRecord> query = BuildQuery(
                    unitOfWork, serialNumber, outcome, workStationNumber, archiveName, resultLevel, startTime, endTime, moduleId, operatorName);

                List<HistoryRecord> data = await _queryExecutor.ToListAsync(query).ConfigureAwait(false);
                return ServiceOperateResult<List<HistoryRecord>>.Success(data);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<List<HistoryRecord>>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<PaginatedList<HistoryRecord>>> QueryPagedHistoryRecordsAsync(
            int current,
            int pageSize,
            string? serialNumber,
            ResultType? outcome,
            string? workStationNumber,
            string? archiveName,
            string? resultLevel,
            DateTime? startTime,
            DateTime? endTime,
            string? moduleId = null,
            string? operatorName = null)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IQueryable<HistoryRecord> query = BuildQuery(
                    unitOfWork, serialNumber, outcome, workStationNumber, archiveName, resultLevel, startTime, endTime, moduleId, operatorName);

                PaginatedList<HistoryRecord> data = await _queryExecutor
                    .ToPaginatedListAsync(query, current, pageSize)
                    .ConfigureAwait(false);

                return ServiceOperateResult<PaginatedList<HistoryRecord>>.Success(data);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<PaginatedList<HistoryRecord>>.FromException(ex);
            }
        }

        /// <summary>
        /// 构建过滤与排序后的查询。两个查询方法共用，避免条件拼接逻辑重复。
        /// 所有条件都以表达式树形式追加，由 EF Core 翻译成 SQL，不会退化为内存过滤。
        /// </summary>
        private static IQueryable<HistoryRecord> BuildQuery(
            IUnitOfWork unitOfWork,
            string? serialNumber,
            ResultType? outcome,
            string? workStationNumber,
            string? archiveName,
            string? resultLevel,
            DateTime? startTime,
            DateTime? endTime,
            string? moduleId = null,
            string? operatorName = null)
        {
            IQueryable<HistoryRecord> query = unitOfWork.Query<HistoryRecord>();

            if (!string.IsNullOrEmpty(serialNumber))
            {
                query = query.Where(record => record.SerialNumber.Contains(serialNumber));
            }
            if (!string.IsNullOrEmpty(workStationNumber))
            {
                query = query.Where(record => record.WorkStationNumber.Contains(workStationNumber));
            }
            if (!string.IsNullOrEmpty(archiveName))
            {
                query = query.Where(record => record.ArchiveName == archiveName);
            }
            if (outcome.HasValue)
            {
                query = query.Where(record => record.Result == outcome.Value);
            }
            if (!string.IsNullOrEmpty(resultLevel))
            {
                query = query.Where(record => record.ResultLevel.Contains(resultLevel));
            }
            if (startTime.HasValue)
            {
                query = query.Where(record => record.RecordTime >= startTime.Value);
            }
            if (endTime.HasValue)
            {
                query = query.Where(record => record.RecordTime <= endTime.Value);
            }
            if (!string.IsNullOrWhiteSpace(moduleId))
            {
                query = query.Where(record => record.ModuleId == moduleId);
            }
            if (!string.IsNullOrWhiteSpace(operatorName))
            {
                query = query.Where(record => record.OperatorName == operatorName);
            }

            return query.OrderByDescending(record => record.RecordTime);
        }

        /// <summary>
        /// 为清理类操作（统计/预览/删除）追加过滤条件：截止时间与结果均为可选，
        /// 条件以表达式树追加，由 EF Core 翻译成 SQL，不会退化为内存过滤。
        /// </summary>
        private static IQueryable<HistoryRecord> ApplyCleanFilter(IQueryable<HistoryRecord> query, DateTime? before, ResultType? result)
        {
            if (before.HasValue)
            {
                query = query.Where(record => record.RecordTime < before.Value);
            }
            if (result.HasValue)
            {
                query = query.Where(record => record.Result == result.Value);
            }

            return query;
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<RetestWindowSnapshot>> GetRetestWindowSnapshotAsync(
            string serialNumber,
            string moduleId,
            DateTime since,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(serialNumber);
            ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();

                // 序列号用精确等值（列表查询的 Contains 模糊匹配命中不了索引，闸口也不允许把相似码算进来）
                IQueryable<HistoryRecord> window = unitOfWork.Query<HistoryRecord>()
                    .Where(record => record.SerialNumber == serialNumber
                        && record.ModuleId == moduleId
                        && record.RecordTime >= since);

                int total = await _queryExecutor.CountAsync(window, cancellationToken).ConfigureAwait(false);
                int ok = await _queryExecutor
                    .CountAsync(window.Where(record => record.Result == ResultType.OK), cancellationToken)
                    .ConfigureAwait(false);
                int ng = await _queryExecutor
                    .CountAsync(window.Where(record => record.Result == ResultType.NG), cancellationToken)
                    .ConfigureAwait(false);
                HistoryRecord? latest = await _queryExecutor
                    .FirstOrDefaultAsync(window.OrderByDescending(record => record.RecordTime), cancellationToken)
                    .ConfigureAwait(false);

                return ServiceOperateResult<RetestWindowSnapshot>.Success(new RetestWindowSnapshot(
                    total,
                    ok,
                    ng,
                    latest is not null,
                    latest?.Result ?? ResultType.None));
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<RetestWindowSnapshot>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> GetDistinctModuleIdsAsync(CancellationToken ct = default)
        {
            using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
            return await unitOfWork.Query<HistoryRecord>()
                .Where(r => r.ModuleId != "")
                .Select(r => r.ModuleId)
                .Distinct()
                .OrderBy(id => id)
                .ToListAsync(ct);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> GetDistinctOperatorNamesAsync(CancellationToken ct = default)
        {
            using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
            return await unitOfWork.Query<HistoryRecord>()
                .Where(r => r.OperatorName != "")
                .Select(r => r.OperatorName)
                .Distinct()
                .OrderBy(name => name)
                .ToListAsync(ct);
        }
    }
}
