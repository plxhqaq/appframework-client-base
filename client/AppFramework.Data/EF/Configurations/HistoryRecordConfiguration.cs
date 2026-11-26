using AppFramework.Entity.History;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AppFramework.Data.EF.Configurations
{
    /// <summary>
    /// <see cref="HistoryRecord"/> 的映射配置。
    /// 保持与旧 OnModelCreating 完全一致的表结构，避免既有数据库文件与新库结构不一致。
    /// </summary>
    public sealed class HistoryRecordConfiguration : IEntityTypeConfiguration<HistoryRecord>
    {
        public void Configure(EntityTypeBuilder<HistoryRecord> builder)
        {
            builder.HasKey(entity => entity.HistoryRecordId);

            // C2: 历史查询常用字段索引
            builder.HasIndex(e => e.RecordTime).IsDescending().HasDatabaseName("IX_HistoryRecord_RecordTime_Desc");
            builder.HasIndex(e => new { e.WorkStationNumber, e.RecordTime }).HasDatabaseName("IX_HistoryRecord_Station_RecordTime");
            builder.HasIndex(e => e.SerialNumber).HasDatabaseName("IX_HistoryRecord_SerialNumber");
            builder.HasIndex(e => e.ArchiveName).HasDatabaseName("IX_HistoryRecord_ArchiveName");
            builder.HasIndex(e => e.ModuleId).HasDatabaseName("IX_HistoryRecord_ModuleId");
            builder.HasIndex(e => e.OperatorName).HasDatabaseName("IX_HistoryRecord_OperatorName");
        }
    }
}
