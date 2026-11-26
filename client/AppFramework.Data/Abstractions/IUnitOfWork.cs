using System.Linq.Expressions;

namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 工作单元。一个工作单元对应一次数据库上下文的生命周期，
    /// 期间的所有仓储共享同一个上下文，因此可以组合跨实体查询、
    /// 累积多处修改并在 <see cref="SaveChanges"/> 时一次性提交。
    /// 用完必须释放（推荐 using），释放后其仓储与 <see cref="Query{TEntity}"/> 不可再使用。
    /// </summary>
    public interface IUnitOfWork : IDisposable, IAsyncDisposable
    {
        /// <summary>
        /// 获取指定实体的仓储。同一工作单元内多次获取返回同一实例
        /// </summary>
        /// <typeparam name="TEntity">实体类型</typeparam>
        IRepository<TEntity> Repository<TEntity>() where TEntity : class;

        /// <summary>
        /// 获取指定实体的底层查询，等价于 <c>Repository&lt;TEntity&gt;().Query</c>，
        /// 用于组合跨实体的连接、分组与投影
        /// </summary>
        /// <typeparam name="TEntity">实体类型</typeparam>
        IQueryable<TEntity> Query<TEntity>() where TEntity : class;

        /// <summary>
        /// 当前是否有未提交的修改
        /// </summary>
        bool HasChanges { get; }

        /// <summary>
        /// 提交所有修改
        /// </summary>
        /// <returns>受影响的记录数</returns>
        int SaveChanges();

        /// <summary>
        /// 异步提交所有修改
        /// </summary>
        /// <returns>受影响的记录数</returns>
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 开启事务。提交或回滚后需释放返回的事务对象
        /// </summary>
        IDatabaseTransaction BeginTransaction();

        /// <summary>
        /// 异步开启事务
        /// </summary>
        Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 按条件在数据库端直接执行删除（不加载实体）。适合删除带大字段（长文本/BLOB）的行，
        /// 避免把整行数据加载进内存；删除立即生效、不经过 SaveChanges，需要原子性时用事务包夹。
        /// </summary>
        /// <typeparam name="TEntity">实体类型</typeparam>
        /// <param name="predicate">删除条件</param>
        /// <returns>删除的行数</returns>
        Task<int> ExecuteDeleteAsync<TEntity>(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default) where TEntity : class;
    }
}
