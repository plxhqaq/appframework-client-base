namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 可读写仓储契约。
    /// 写操作只修改工作单元内实体的跟踪状态，
    /// 必须调用 <see cref="IUnitOfWork.SaveChanges"/> 或 <see cref="IUnitOfWork.SaveChangesAsync"/> 才会真正落库；
    /// 也可以直接使用 <see cref="IUnitOfWorkFactory.Execute(System.Action{IUnitOfWork})"/> 系列便捷方法自动提交。
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    public interface IRepository<TEntity> : IReadOnlyRepository<TEntity> where TEntity : class
    {
        /// <summary>
        /// 新增实体
        /// </summary>
        void Add(TEntity entity);

        /// <summary>
        /// 批量新增实体
        /// </summary>
        void AddRange(IEnumerable<TEntity> entities);

        /// <summary>
        /// 更新实体。按主键定位已跟踪的实体后覆盖其字段值，
        /// 因此可以安全传入新构造出来的、未被跟踪的实体实例。
        /// </summary>
        void Update(TEntity entity);

        /// <summary>
        /// 批量更新实体
        /// </summary>
        void UpdateRange(IEnumerable<TEntity> entities);

        /// <summary>
        /// 删除实体。按主键定位已跟踪的实体后删除，
        /// 因此可以安全传入新构造出来的、未被跟踪的实体实例。
        /// </summary>
        void Remove(TEntity entity);

        /// <summary>
        /// 批量删除实体
        /// </summary>
        void RemoveRange(IEnumerable<TEntity> entities);

        /// <summary>
        /// 按条件批量删除
        /// </summary>
        /// <param name="predicate">删除条件</param>
        /// <returns>被标记删除的实体数量</returns>
        int RemoveWhere(System.Linq.Expressions.Expression<Func<TEntity, bool>> predicate);

        /// <summary>
        /// 异步新增实体
        /// </summary>
        Task AddAsync(TEntity entity, CancellationToken cancellationToken = default);

        /// <summary>
        /// 异步批量新增实体
        /// </summary>
        Task AddRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default);

        /// <summary>
        /// 异步按条件批量删除
        /// </summary>
        Task<int> RemoveWhereAsync(System.Linq.Expressions.Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default);
    }
}
