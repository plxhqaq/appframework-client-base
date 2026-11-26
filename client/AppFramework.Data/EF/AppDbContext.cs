using AppFramework.Core.Internationalization;
using AppFramework.Data.EF.Configurations;
using AppFramework.Entity.History;
using AppFramework.Entity.Statistics;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.EF
{
    /// <summary>
    /// 历史记录库上下文（<c>{app}\Data\Database\AppDataBase.db</c>）：只含历史明细与统计桶四张表。
    /// 用户/角色/登录设置已拆到系统库 <see cref="System.SystemDbContext"/>，本上下文<b>不得</b>再出现 Sys* 实体——
    /// 那会让历史库（跟着安装目录走、可被卸载删除）重新背上账号数据。
    /// 每个工作单元持有一个独立实例，用完即释放，因此不存在跨线程共用同一上下文的问题。
    /// </summary>
    public class AppDbContext : AppDbContextBase
    {
        private readonly DatabaseConnectionResolver? _connectionResolver;

        /// <summary>
        /// 由工作单元工厂创建时使用。连接配置在 <see cref="OnConfiguring"/> 中按当前配置解析，
        /// 因此配置文件被修改后，新建的上下文即使用新配置。
        /// </summary>
        public AppDbContext(DatabaseConnectionResolver connectionResolver)
        {
            _connectionResolver = connectionResolver ?? throw new ArgumentNullException(nameof(connectionResolver));
        }

        /// <summary>
        /// 由外部提供完整选项时使用，例如设计时工具与单元测试
        /// </summary>
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        #region 历史记录

        public DbSet<HistoryRecord> HistoryRecords => Set<HistoryRecord>();

        public DbSet<HistoryRecordData> HistoryRecordDatas => Set<HistoryRecordData>();

        #endregion

        #region 统计桶（F9：独立计数器 / 日桶，与历史明细解耦）

        public DbSet<StatisticsCounterRow> StatisticsCounters => Set<StatisticsCounterRow>();

        public DbSet<StatisticsDailyRow> StatisticsDailyBuckets => Set<StatisticsDailyRow>();

        #endregion

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            if (optionsBuilder.IsConfigured)
            {
                return;
            }
            if (_connectionResolver is null)
            {
                throw new InvalidOperationException(LanguageManager.Instance["EXC_DbContextRequired"]);
            }
            _connectionResolver.Configure(optionsBuilder);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            // 显式逐个应用本库的映射配置：不用 ApplyConfigurationsFromAssembly 全量扫描，
            // 避免系统库的 Sys* 配置被历史库一并带上（那样迁移里会重新冒出 Sys* 表）。
            modelBuilder.ApplyConfiguration(new HistoryRecordConfiguration());
            modelBuilder.ApplyConfiguration(new HistoryRecordDataConfiguration());
            modelBuilder.ApplyConfiguration(new StatisticsCounterRowConfiguration());
            modelBuilder.ApplyConfiguration(new StatisticsDailyRowConfiguration());
        }
    }
}
