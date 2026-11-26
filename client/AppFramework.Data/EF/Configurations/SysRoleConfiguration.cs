using AppFramework.Entity.SysUserManage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AppFramework.Data.EF.Configurations
{
    /// <summary>
    /// <see cref="SysRole"/> 的映射配置。
    /// <c>RolePermissions</c> 为枚举基元集合，由 EF Core 约定以 json 列存储，此处不做额外干预。
    /// </summary>
    public sealed class SysRoleConfiguration : IEntityTypeConfiguration<SysRole>
    {
        public void Configure(EntityTypeBuilder<SysRole> builder)
        {
            builder.HasKey(entity => entity.SysRoleId);
        }
    }
}
