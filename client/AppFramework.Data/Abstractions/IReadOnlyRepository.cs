using System.Linq.Expressions;
using AppFramework.Data.Query;

namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 只读仓储契约。
    /// 仓储从 <see cref="IUnitOfWork"/> 获取，其生命周期与工作单元一致；
    /// <see cref="Query"/> 只能在工作单元释放前使用。
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    public interface IReadOnlyRepository<TEntity> where TEntity : class
    {
        /// <summary>
        /// 底层查询，用于组合跨实体的复杂查询（连接、分组、投影）
        /// </summary>
        IQueryable<TEntity> Query { get; }

        /// <summary>
        /// 默认排序属性名，通常为实体主键。供按属性名排序时作为回退值
        /// </summary>
        string? DefaultSortProperty { get; }

        // ---------- 异步 ----------

        /// <summary>
        /// 查询全部
        /// </summary>
        Task<List<TEntity>> ToListAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 按条件查询
        /// </summary>
        Task<List<TEntity>> ToListAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default);

        /// <summary>
        /// 按条件取第一条，无匹配时返回 null
        /// </summary>
        Task<TEntity?> FirstOrDefaultAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default);

        /// <summary>
        /// 按条件取唯一一条，不存在或多条时抛出异常
        /// </summary>
        Task<TEntity?> SingleOrDefaultAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default);

        /// <summary>
        /// 统计总条数
        /// </summary>
        Task<int> CountAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 按条件统计条数
        /// </summary>
        Task<int> CountAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default);

        /// <summary>
        /// 按条件判断是否存在
        /// </summary>
        Task<bool> AnyAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default);

        /// <summary>
        /// 分页查询，返回当前页数据与总条数
        /// </summary>
        /// <param name="request">分页与排序请求</param>
        /// <param name="predicate">过滤条件，可为空</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<PagedResult<TEntity>> GetPagedAsync(
            PagedRequest request,
            Expression<Func<TEntity, bool>>? predicate = null,
            CancellationToken cancellationToken = default);

        // ---------- 同步 ----------

        /// <summary>
        /// 查询全部
        /// </summary>
        List<TEntity> ToList();

        /// <summary>
        /// 按条件查询
        /// </summary>
        List<TEntity> ToList(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// 按条件取第一条，无匹配时返回 null
        /// </summary>
        TEntity? FirstOrDefault(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// 统计总条数
        /// </summary>
        int Count();

        /// <summary>
        /// 按条件统计条数
        /// </summary>
        int Count(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// 按条件判断是否存在
        /// </summary>
        bool Any(Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// 分页查询，返回当前页数据与总条数
        /// </summary>
        PagedResult<TEntity> GetPaged(PagedRequest request, Expression<Func<TEntity, bool>>? predicate = null);
    }
}
