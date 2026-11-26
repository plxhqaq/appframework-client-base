using AppFramework.Data.Abstractions;
using Microsoft.EntityFrameworkCore.Storage;

namespace AppFramework.Data.EF.UnitOfWork
{
    /// <summary>
    /// EF Core 事务的包装，使上层无需引用 EF 的事务类型
    /// </summary>
    internal sealed class EfDatabaseTransaction : IDatabaseTransaction
    {
        private readonly IDbContextTransaction _transaction;

        public EfDatabaseTransaction(IDbContextTransaction transaction)
        {
            _transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
        }

        public void Commit() => _transaction.Commit();

        public Task CommitAsync(CancellationToken cancellationToken = default) => _transaction.CommitAsync(cancellationToken);

        public void Rollback() => _transaction.Rollback();

        public Task RollbackAsync(CancellationToken cancellationToken = default) => _transaction.RollbackAsync(cancellationToken);

        public void Dispose() => _transaction.Dispose();
    }
}
