using AppFramework.Entity.Statistics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AppFramework.Data.EF.Configurations
{
    /// <summary>
    /// <see cref="StatisticsDailyRow"/> 的映射配置（F9 日桶表，近 7 天趋势数据源）。
    /// 复合主键 = (BucketDate, ShiftKind)，并对 BucketDate 建索引以加速按日窗口读取。
    /// </summary>
    public sealed class StatisticsDailyRowConfiguration : IEntityTypeConfiguration<StatisticsDailyRow>
    {
        public void Configure(EntityTypeBuilder<StatisticsDailyRow> builder)
        {
            builder.ToTable("StatisticsDailyBuckets");
            builder.HasKey(entity => new { entity.BucketDate, entity.ShiftKind });
            builder.HasIndex(entity => entity.BucketDate).HasDatabaseName("IX_StatisticsDailyBuckets_BucketDate");
            builder.Property(entity => entity.OkCount).IsRequired();
            builder.Property(entity => entity.NgCount).IsRequired();
            builder.Property(entity => entity.NaCount).IsRequired();
        }
    }
}
