using AppFramework.Data.Service.Base;
using AppFramework.Entity.Statistics;

namespace AppFramework.Data.Service.Statistics
{
    /// <summary>
    /// 统计桶持久化存储（F9）。承载「独立计数器表 + 日桶表」的读写，以及供重建使用的历史投影查询，
    /// 使统计计数与历史明细查询解耦、不再在内存持有明细。
    /// 每次操作经 <see cref="Abstractions.IUnitOfWorkFactory"/> 取独立工作单元，可注册为单例多线程调用。
    /// </summary>
    public interface IStatisticsStore
    {
        /// <summary>
        /// 加载用于重建的历史投影（仅 RecordTime + Result）。
        /// </summary>
        /// <param name="from">起始时刻（含）；为 null 表示全部历史</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ServiceOperateResult<List<HistorySample>>> LoadSamplesAsync(DateTime? from, CancellationToken cancellationToken = default);

        /// <summary>
        /// 全量替换持久化桶：原子地清空两张表并写入给定行（检查点回填用）。
        /// </summary>
        Task<ServiceOperateResult<bool>> PersistBucketsAsync(
            IReadOnlyList<StatisticsCounterRow> counters,
            IReadOnlyList<StatisticsDailyRow> dailies,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// 读取当前持久化桶（供「信任已存桶、跳过全量重建」路径与测试对账）。
        /// </summary>
        Task<ServiceOperateResult<StatisticsBucketSnapshot>> LoadBucketsAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>一次读取到的持久化桶集合</summary>
    public sealed class StatisticsBucketSnapshot
    {
        /// <summary>计数器行</summary>
        public IReadOnlyList<StatisticsCounterRow> Counters { get; init; } = [];

        /// <summary>日桶行</summary>
        public IReadOnlyList<StatisticsDailyRow> Dailies { get; init; } = [];
    }
}
