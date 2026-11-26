using AppFramework.Data.Abstractions;

namespace AppFramework.Data.Service
{
    /// <summary>
    /// 分页查询扩展。基于 <see cref="IAsyncQueryExecutor"/> 而非具体 ORM，
    /// 因此服务层不再需要引用 EntityFrameworkCore。
    /// </summary>
    public static class PaginatedListExtensions
    {
        /// <summary>
        /// 异步取分页数据。先统计总条数，再取当前页
        /// </summary>
        /// <typeparam name="T">数据类型</typeparam>
        /// <param name="executor">异步查询执行器</param>
        /// <param name="source">已应用过滤与排序的查询</param>
        /// <param name="pageIndex">页码，从 1 开始</param>
        /// <param name="pageSize">每页条数</param>
        /// <param name="cancellationToken">取消令牌</param>
        public static async Task<PaginatedList<T>> ToPaginatedListAsync<T>(
            this IAsyncQueryExecutor executor,
            IQueryable<T> source,
            int pageIndex,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(executor);
            ArgumentNullException.ThrowIfNull(source);

            int normalizedPageIndex = pageIndex < 1 ? 1 : pageIndex;
            int totalCount = await executor.CountAsync(source, cancellationToken).ConfigureAwait(false);
            if (totalCount == 0)
            {
                return new PaginatedList<T>([], 0, normalizedPageIndex, pageSize);
            }

            List<T> items = await executor
                .ToListAsync(source.Skip((normalizedPageIndex - 1) * pageSize).Take(pageSize), cancellationToken)
                .ConfigureAwait(false);

            return new PaginatedList<T>(items, totalCount, normalizedPageIndex, pageSize);
        }
    }
}
