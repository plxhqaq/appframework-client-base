using AppFramework.Entity.History;
using AppFramework.Service.Statistics.Models;

namespace AppFramework.Service.Statistics
{
    /// <summary>
    /// 数据统计服务：系统启动时以历史投影（仅时刻与结果）重建统计桶，测试结束对单条记录增量累加，
    /// 不在内存持有历史明细；对外提供「计数统计（自统计开始时间以来、上不封顶）」与「近 7 天每日统计」快照（均含白夜班）。
    /// 桶另持久化到独立计数器表 / 日桶表，与历史明细查询解耦。
    /// 每次操作内部自锁，可安全注册为单例并被多线程调用。
    /// </summary>
    public interface IStatisticsService
    {
        /// <summary>
        /// 统计数据变化（初始化完成/增量更新/计数重置/班次设置变更）时触发。
        /// 回调可能在调用线程（含线程池线程）上执行，更新 UI 需自行切换线程。
        /// </summary>
        event EventHandler? StatisticsChanged;

        /// <summary>初始化（幂等）：以历史投影流式重建统计桶并持久化。系统启动时调用一次，可重复调用兜底</summary>
        Task InitializeAsync();

        /// <summary>增量添加一条已入库的历史记录（测试结束保存成功后调用）</summary>
        /// <param name="record">已入库的历史记录</param>
        /// <param name="moduleId">测试模块 ID（标识测试类型，用于按模块维度统计）</param>
        void AddRecord(HistoryRecord record, string moduleId = "");

        /// <summary>清理已从数据库删除的历史记录后重建统计（数据清理后调用，保证统计与库内数据一致）</summary>
        /// <param name="ids">已删除的记录 ID 集合</param>
        void RemoveRecords(IReadOnlyCollection<Guid> ids);

        /// <summary>重置计数：将统计开始时间设为当前时间（写入 CustomSettings），此后计数从该时间重新统计</summary>
        void ResetCounter();

        /// <summary>更新白夜班时间段（写入 CustomSettings 并立即生效）</summary>
        void UpdateShift(StatisticsShiftSetting shift);

        /// <summary>读取当前白夜班时间段设置（副本）</summary>
        StatisticsShiftSetting GetShift();

        /// <summary>按当前内存记录计算统计快照</summary>
        StatisticsSnapshot GetSnapshot();

        /// <summary>获取按模块维度的统计快照（键 = ModuleId）</summary>
        IReadOnlyDictionary<string, ModuleStatisticsSnapshot> GetModuleStatistics();
    }
}
