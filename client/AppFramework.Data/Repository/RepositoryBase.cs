using System.Linq.Expressions;
using AppFramework.Data.Abstractions;
using AppFramework.Data.Query;

namespace AppFramework.Data.Repository
{
    /// <summary>
    /// 仓储抽象基类。所有能仅凭 <see cref="IQueryable{TEntity}"/> 表达的查询与批量逻辑
    /// 都在此实现一次，具体 ORM 的子类只需提供查询源与三个单实体写入方法。
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    public abstract class RepositoryBase<TEntity> : IRepository<TEntity> where TEntity : class
    {
        private readonly IAsyncQueryExecutor _executor;

        protected RepositoryBase(IAsyncQueryExecutor executor)
        {
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        }

        /// <summary>
        /// 异步查询执行器，供子类实现自定义查询时复用
        /// </summary>
        protected IAsyncQueryExecutor Executor => _executor;

        /// <inheritdoc />
        public abstract IQueryable<TEntity> Query { get; }

        /// <inheritdoc />
        public virtual string? DefaultSortProperty => null;

        #region 写入（由具体 ORM 实现）

        /// <inheritdoc />
        public abstract void Add(TEntity entity);

        /// <inheritdoc />
        public abstract void Update(TEntity entity);

        /// <inheritdoc />
        public abstract void Remove(TEntity entity);

        /// <inheritdoc />
        public virtual void AddRange(IEnumerable<TEntity> entities)
        {
            ArgumentNullException.ThrowIfNull(entities);
            foreach (TEntity entity in entities)
            {
                Add(entity);
            }
        }

        /// <inheritdoc />
        public virtual void UpdateRange(IEnumerable<TEntity> entities)
        {
            ArgumentNullException.ThrowIfNull(entities);
            foreach (TEntity entity in entities)
            {
                Update(entity);
            }
        }

        /// <inheritdoc />
        public virtual void RemoveRange(IEnumerable<TEntity> entities)
        {
            ArgumentNullException.ThrowIfNull(entities);
            foreach (TEntity entity in entities)
            {
                Remove(entity);
            }
        }

        /// <inheritdoc />
        public virtual int RemoveWhere(Expression<Func<TEntity, bool>> predicate)
        {
            List<TEntity> matched = ToList(predicate);
            RemoveRange(matched);
            return matched.Count;
        }

        /// <inheritdoc />
        public virtual Task AddAsync(TEntity entity, CancellationToken cancellationToken = default)
        {
            // 加入跟踪状态本身是同步的，落库发生在 SaveChangesAsync
            Add(entity);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public virtual Task AddRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
        {
            AddRange(entities);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public virtual async Task<int> RemoveWhereAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        {
            List<TEntity> matched = await ToListAsync(predicate, cancellationToken).ConfigureAwait(false);
            RemoveRange(matched);
            return matched.Count;
        }

        #endregion

        #region 异步查询

        /// <inheritdoc />
        public Task<List<TEntity>> ToListAsync(CancellationToken cancellationToken = default)
        {
            return _executor.ToListAsync(Query, cancellationToken);
        }

        /// <inheritdoc />
        public Task<List<TEntity>> ToListAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return _executor.ToListAsync(Query.Where(predicate), cancellationToken);
        }

        /// <inheritdoc />
        public Task<TEntity?> FirstOrDefaultAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return _executor.FirstOrDefaultAsync(Query.Where(predicate), cancellationToken);
        }

        /// <inheritdoc />
        public Task<TEntity?> SingleOrDefaultAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return _executor.SingleOrDefaultAsync(Query.Where(predicate), cancellationToken);
        }

        /// <inheritdoc />
        public Task<int> CountAsync(CancellationToken cancellationToken = default)
        {
            return _executor.CountAsync(Query, cancellationToken);
        }

        /// <inheritdoc />
        public Task<int> CountAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return _executor.CountAsync(Query.Where(predicate), cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> AnyAsync(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return _executor.AnyAsync(Query.Where(predicate), cancellationToken);
        }

        /// <inheritdoc />
        public async Task<PagedResult<TEntity>> GetPagedAsync(
            PagedRequest request,
            Expression<Func<TEntity, bool>>? predicate = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            IQueryable<TEntity> query = predicate is null ? Query : Query.Where(predicate);
            int totalCount = await _executor.CountAsync(query, cancellationToken).ConfigureAwait(false);
            if (totalCount == 0)
            {
                return PagedResult<TEntity>.Empty(request.NormalizedPageIndex, request.IsPaged ? request.PageSize : 0);
            }

            List<TEntity> items = await _executor
                .ToListAsync(ApplyPaging(query, request, totalCount), cancellationToken)
                .ConfigureAwait(false);

            return new PagedResult<TEntity>(items, totalCount, request.NormalizedPageIndex, request.IsPaged ? request.PageSize : 0);
        }

        #endregion

        #region 同步查询

        /// <inheritdoc />
        public List<TEntity> ToList()
        {
            return [.. Query];
        }

        /// <inheritdoc />
        public List<TEntity> ToList(Expression<Func<TEntity, bool>> predicate)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return [.. Query.Where(predicate)];
        }

        /// <inheritdoc />
        public TEntity? FirstOrDefault(Expression<Func<TEntity, bool>> predicate)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return Query.FirstOrDefault(predicate);
        }

        /// <inheritdoc />
        public int Count()
        {
            return Query.Count();
        }

        /// <inheritdoc />
        public int Count(Expression<Func<TEntity, bool>> predicate)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return Query.Count(predicate);
        }

        /// <inheritdoc />
        public bool Any(Expression<Func<TEntity, bool>> predicate)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            return Query.Any(predicate);
        }

        /// <inheritdoc />
        public PagedResult<TEntity> GetPaged(PagedRequest request, Expression<Func<TEntity, bool>>? predicate = null)
        {
            ArgumentNullException.ThrowIfNull(request);

            IQueryable<TEntity> query = predicate is null ? Query : Query.Where(predicate);
            int totalCount = query.Count();
            if (totalCount == 0)
            {
                return PagedResult<TEntity>.Empty(request.NormalizedPageIndex, request.IsPaged ? request.PageSize : 0);
            }

            List<TEntity> items = [.. ApplyPaging(query, request, totalCount)];
            return new PagedResult<TEntity>(items, totalCount, request.NormalizedPageIndex, request.IsPaged ? request.PageSize : 0);
        }

        #endregion

        /// <summary>
        /// 应用排序与分页。排序字段缺省时回退到 <see cref="DefaultSortProperty"/>，
        /// 仍无法确定时抛出异常，而不是静默地不排序。
        /// </summary>
        private IQueryable<TEntity> ApplyPaging(IQueryable<TEntity> query, PagedRequest request, int totalCount)
        {
            IOrderedQueryable<TEntity> ordered = SortExpressionBuilder.Apply(
                query,
                request.SortBy,
                request.SortDirection,
                DefaultSortProperty);

            if (!request.IsPaged)
            {
                return ordered;
            }

            // 总数已知时可跳过越界的页，避免无意义的数据库往返
            if (request.SkipCount >= totalCount)
            {
                return Query.Take(0);
            }
            return ordered.Skip(request.SkipCount).Take(request.PageSize);
        }
    }
}
