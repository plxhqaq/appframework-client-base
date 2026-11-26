using AppFramework.Entity.History;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AppFramework.Data.EF.Configurations
{
    /// <summary>
    /// <see cref="HistoryRecordData"/> 的映射配置。
    /// 主键为 HistoryRecordId 自身，与历史记录按 Id 手工对应，不建导航属性。
    /// </summary>
    public sealed class HistoryRecordDataConfiguration : IEntityTypeConfiguration<HistoryRecordData>
    {
        public void Configure(EntityTypeBuilder<HistoryRecordData> builder)
        {
            builder.HasKey(entity => entity.HistoryRecordId);

            // C2: 按创建时间范围查询数据行时走索引
            builder.HasIndex(e => e.CreateTime).IsDescending().HasDatabaseName("IX_HistoryRecordData_CreateTime_Desc");
        }
    }
}
