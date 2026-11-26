using AppFramework.Entity.Statistics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AppFramework.Data.EF.Configurations
{
    /// <summary>
    /// <see cref="StatisticsCounterRow"/> 的映射配置（F9 独立计数器表）。
    /// 主键即班次维度，全表固定白/夜/合计三行。
    /// </summary>
    public sealed class StatisticsCounterRowConfiguration : IEntityTypeConfiguration<StatisticsCounterRow>
    {
        public void Configure(EntityTypeBuilder<StatisticsCounterRow> builder)
        {
            builder.ToTable("StatisticsCounters");
            builder.HasKey(entity => entity.ShiftKind);
            builder.Property(entity => entity.OkCount).IsRequired();
            builder.Property(entity => entity.NgCount).IsRequired();
            builder.Property(entity => entity.NaCount).IsRequired();
        }
    }
}
