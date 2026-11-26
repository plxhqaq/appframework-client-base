using AppFramework.Entity.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace AppFramework.Data.EF
{
    /// <summary>
    /// 应用内所有 EF Core 上下文的公共基类，只承载与「具体是哪个库」无关的横切逻辑（审计时间戳）。
    /// 历史库（<see cref="AppDbContext"/>）与系统库（<see cref="System.SystemDbContext"/>）的连接解析、
    /// DbSet 与实体映射各自独立、互不引用对方的实体类型——这是「两库物理分离」在代码侧的唯一约束：
    /// 一个上下文只认识自己那几张表，迁移也就只会生成本库的表。
    /// </summary>
    public abstract class AppDbContextBase : DbContext
    {
        /// <summary>供派生类按需在 <see cref="DbContext.OnConfiguring"/> 中自行配置连接。</summary>
        protected AppDbContextBase()
        {
        }

        /// <summary>由外部提供完整选项时使用，例如设计时工具与单元测试。</summary>
        protected AppDbContextBase(DbContextOptions options) : base(options)
        {
        }

        #region 审计时间戳

        public override int SaveChanges()
        {
            ApplyAuditTimestamps();
            return base.SaveChanges();
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            ApplyAuditTimestamps();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            ApplyAuditTimestamps();
            return base.SaveChangesAsync(cancellationToken);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            ApplyAuditTimestamps();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        /// <summary>
        /// 保存前统一维护审计时间戳，替代原先散落在各服务中的 UpdateTime = DateTime.Now
        /// </summary>
        private void ApplyAuditTimestamps()
        {
            DateTime now = DateTime.Now;
            foreach (EntityEntry<IAuditedEntity> entry in ChangeTracker.Entries<IAuditedEntity>())
            {
                switch (entry.State)
                {
                    case EntityState.Added:
                        if (entry.Entity.CreateTime == default)
                        {
                            entry.Entity.CreateTime = now;
                        }
                        entry.Entity.UpdateTime = now;
                        break;

                    case EntityState.Modified:
                        entry.Entity.UpdateTime = now;
                        break;
                }
            }
        }

        #endregion
    }
}
