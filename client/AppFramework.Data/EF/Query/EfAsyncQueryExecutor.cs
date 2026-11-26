using AppFramework.Data.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace AppFramework.Data.EF.Query
{
    /// <summary>
    /// 基于 EF Core 的异步查询执行器。
    /// 对非 EF 的 <see cref="IQueryable{T}"/>（例如内存集合）自动退化为同步执行，
    /// 因此上层服务与单元测试都无需关心查询是否真的来自数据库。
    /// 本类无状态，可安全地注册为单例并被多线程共享。
    /// </summary>
    public sealed class EfAsyncQueryExecutor : IAsyncQueryExecutor
    {
        /// <inheritdoc />
        public Task<List<T>> ToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            return IsAsync(query)
                ? query.ToListAsync(cancellationToken)
                : Task.FromResult(query.ToList());
        }

        /// <inheritdoc />
        public Task<T?> FirstOrDefaultAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default) where T : class
        {
            ArgumentNullException.ThrowIfNull(query);
            return IsAsync(query)
                ? query.FirstOrDefaultAsync(cancellationToken)!
                : Task.FromResult(query.FirstOrDefault());
        }

        /// <inheritdoc />
        public Task<T?> SingleOrDefaultAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default) where T : class
        {
            ArgumentNullException.ThrowIfNull(query);
            return IsAsync(query)
                ? query.SingleOrDefaultAsync(cancellationToken)!
                : Task.FromResult(query.SingleOrDefault());
        }

        /// <inheritdoc />
        public Task<int> CountAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            return IsAsync(query)
                ? query.CountAsync(cancellationToken)
                : Task.FromResult(query.Count());
        }

        /// <inheritdoc />
        public Task<bool> AnyAsync<T>(IQueryable<T> query, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            return IsAsync(query)
                ? query.AnyAsync(cancellationToken)
                : Task.FromResult(query.Any());
        }

        private static bool IsAsync<T>(IQueryable<T> query)
        {
            return query.Provider is IAsyncQueryProvider;
        }
    }
}
