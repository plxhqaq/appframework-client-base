using AppFramework.Data.Abstractions;
using AppFramework.Data.Service.Base;
using AppFramework.Entity.History;
using AppFramework.Entity.Statistics;

namespace AppFramework.Data.Service.Statistics
{
    /// <inheritdoc cref="IStatisticsStore" />
    public sealed class StatisticsStore : IStatisticsStore
    {
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IAsyncQueryExecutor _queryExecutor;

        public StatisticsStore(IUnitOfWorkFactory unitOfWorkFactory, IAsyncQueryExecutor queryExecutor)
        {
            _unitOfWorkFactory = unitOfWorkFactory ?? throw new ArgumentNullException(nameof(unitOfWorkFactory));
            _queryExecutor = queryExecutor ?? throw new ArgumentNullException(nameof(queryExecutor));
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<List<HistorySample>>> LoadSamplesAsync(
            DateTime? from, CancellationToken cancellationToken = default)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IQueryable<HistoryRecord> source = unitOfWork.Query<HistoryRecord>();
                if (from.HasValue)
                {
                    // 提取非空局部变量：避免表达式树内访问可空类型 .Value 导致参数提取异常
                    DateTime fromValue = from.Value;
                    source = source.Where(record => record.RecordTime >= fromValue);
                }

                // 仅投影所需列，数据库端翻译为 SELECT RecordTime, Result, ModuleId，不加载整行、不驻留明细
                List<HistorySample> samples = await _queryExecutor
                    .ToListAsync(
                        source.Select(record => new HistorySample
                        {
                            RecordTime = record.RecordTime,
                            Result = record.Result,
                            ModuleId = record.ModuleId
                        }),
                        cancellationToken)
                    .ConfigureAwait(false);

                return ServiceOperateResult<List<HistorySample>>.Success(samples);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<List<HistorySample>>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<bool>> PersistBucketsAsync(
            IReadOnlyList<StatisticsCounterRow> counters,
            IReadOnlyList<StatisticsDailyRow> dailies,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(counters);
            ArgumentNullException.ThrowIfNull(dailies);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                using IDatabaseTransaction transaction = await unitOfWork
                    .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

                // 全量替换：先清空两张桶表（数据库端删除，不加载实体），再写入本次结果，同一事务提交
                await unitOfWork.ExecuteDeleteAsync<StatisticsCounterRow>(_ => true, cancellationToken).ConfigureAwait(false);
                await unitOfWork.ExecuteDeleteAsync<StatisticsDailyRow>(_ => true, cancellationToken).ConfigureAwait(false);

                unitOfWork.Repository<StatisticsCounterRow>().AddRange(counters);
                unitOfWork.Repository<StatisticsDailyRow>().AddRange(dailies);
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ServiceOperateResult<bool>.Success(true);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<bool>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public async Task<ServiceOperateResult<StatisticsBucketSnapshot>> LoadBucketsAsync(
            CancellationToken cancellationToken = default)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                List<StatisticsCounterRow> counters = await _queryExecutor
                    .ToListAsync(unitOfWork.Query<StatisticsCounterRow>(), cancellationToken)
                    .ConfigureAwait(false);
                List<StatisticsDailyRow> dailies = await _queryExecutor
                    .ToListAsync(unitOfWork.Query<StatisticsDailyRow>(), cancellationToken)
                    .ConfigureAwait(false);

                return ServiceOperateResult<StatisticsBucketSnapshot>.Success(
                    new StatisticsBucketSnapshot { Counters = counters, Dailies = dailies });
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<StatisticsBucketSnapshot>.FromException(ex);
            }
        }
    }
}
