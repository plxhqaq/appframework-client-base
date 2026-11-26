using AppFramework.Entity.SysUserManage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AppFramework.Data.EF.Configurations
{
    /// <summary>
    /// <see cref="SysLoginSetting"/> 的映射配置。
    /// 旧实现未声明主键，依赖 EF 按「类名 + Id」的约定推断；此处显式声明，避免约定变化带来的风险。
    /// </summary>
    public sealed class SysLoginSettingConfiguration : IEntityTypeConfiguration<SysLoginSetting>
    {
        public void Configure(EntityTypeBuilder<SysLoginSetting> builder)
        {
            builder.HasKey(entity => entity.SysLoginSettingId);
        }
    }
}
