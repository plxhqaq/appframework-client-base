using AppFramework.Entity.SysUserManage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AppFramework.Data.EF.Configurations
{
    /// <summary>
    /// <see cref="SysUser"/> 的映射配置。
    /// 仅显式声明主键，其余保持 EF 约定，与旧 OnModelCreating 生成的表结构一致，
    /// 避免既有数据库文件与新库结构不匹配。
    /// </summary>
    public sealed class SysUserConfiguration : IEntityTypeConfiguration<SysUser>
    {
        public void Configure(EntityTypeBuilder<SysUser> builder)
        {
            builder.HasKey(entity => entity.SysUserId);
        }
    }
}
