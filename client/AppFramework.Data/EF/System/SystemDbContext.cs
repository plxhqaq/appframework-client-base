using AppFramework.Core.Internationalization;
using AppFramework.Data.EF.Configurations;
using AppFramework.Entity.SysUserManage;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.EF.System
{
    /// <summary>
    /// 系统库上下文（<c>%LocalAppData%\AppFramework\System\AppSystem.db</c>）：只含用户/角色/登录设置三张表。
    /// 与历史库 <see cref="AppDbContext"/> 物理分离——账号数据不随应用安装目录走，卸载/升级都不受影响。
    /// </summary>
    public class SystemDbContext : AppDbContextBase
    {
        private readonly SystemDatabaseConnectionResolver? _connectionResolver;

        /// <summary>由工作单元工厂/初始化器创建时使用（连接固定，无配置项）。</summary>
        public SystemDbContext(SystemDatabaseConnectionResolver connectionResolver)
        {
            _connectionResolver = connectionResolver ?? throw new ArgumentNullException(nameof(connectionResolver));
        }

        /// <summary>由外部提供完整选项时使用，例如设计时工具与单元测试。</summary>
        public SystemDbContext(DbContextOptions<SystemDbContext> options) : base(options)
        {
        }

        public DbSet<SysRole> SysRoles => Set<SysRole>();

        public DbSet<SysUser> SysUsers => Set<SysUser>();

        public DbSet<SysLoginSetting> SysLoginSettings => Set<SysLoginSetting>();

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
            // 只应用本库三个实体配置：历史/统计配置绝不能进来，否则迁移会在系统库里建历史表。
            modelBuilder.ApplyConfiguration(new SysRoleConfiguration());
            modelBuilder.ApplyConfiguration(new SysUserConfiguration());
            modelBuilder.ApplyConfiguration(new SysLoginSettingConfiguration());
        }
    }
}
