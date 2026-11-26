namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 异步查询执行器。把 <see cref="IQueryable{T}"/> 异步物化的能力抽象出来，
    /// 使上层（服务层）无需引用任何具体的 ORM 程序集即可完成异步查询。
    /// </summary>
    public interface IAsyncQueryExecutor
    {
        /// <summary>
        /// 异步物化为列表
        /// </summary>
        Task<List<T>> ToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default);

        /// <summary>
        /// 异步取第一条，无匹配时返回 null
        /// </summary>
        Task<T?> FirstOrDefaultAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default) where T : class;

        /// <summary>
        /// 异步取唯一一条，不存在或多条时抛出异常
        /// </summary>
        Task<T?> SingleOrDefaultAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default) where T : class;

        /// <summary>
        /// 异步统计条数
        /// </summary>
        Task<int> CountAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default);

        /// <summary>
        /// 异步判断是否存在
        /// </summary>
        Task<bool> AnyAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default);
    }
}
