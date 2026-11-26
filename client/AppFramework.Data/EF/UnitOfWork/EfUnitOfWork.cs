using System.Linq.Expressions;
using AppFramework.Data.Abstractions;
using AppFramework.Data.UnitOfWork;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.EF.UnitOfWork
{
    /// <summary>
    /// 基于 EF Core 的工作单元。持有一个独立的 <see cref="DbContext"/>（历史库或系统库），
    /// 释放时一并释放该上下文，因此上下文的生命周期严格等于一次工作单元。
    /// 上下文按基类接收：
    /// <see cref="AppDbContext"/>（历史）与 <see cref="System.SystemDbContext"/>（系统）共用同一套工作单元/
    /// 仓储实现，不必为两个库各写一份。
    /// </summary>
    public sealed class EfUnitOfWork : UnitOfWorkBase, ISqliteMaintenanceOperations
    {
        private readonly DbContext _context;
        private readonly IAsyncQueryExecutor _executor;

        public EfUnitOfWork(DbContext context, IAsyncQueryExecutor executor)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        }

        /// <inheritdoc />
        public override bool HasChanges => _context.ChangeTracker.HasChanges();

        /// <inheritdoc />
        protected override IRepository<TEntity> CreateRepository<TEntity>()
        {
            return new Repositories.EfRepository<TEntity>(_context, _executor);
        }

        /// <inheritdoc />
        public override int SaveChanges() => _context.SaveChanges();

        /// <inheritdoc />
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => _context.SaveChangesAsync(cancellationToken);

        /// <inheritdoc />
        public override IDatabaseTransaction BeginTransaction()
            => new EfDatabaseTransaction(_context.Database.BeginTransaction());

        /// <inheritdoc />
        public override async Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
            => new EfDatabaseTransaction(await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false));

        /// <inheritdoc />
        public override async Task<int> ExecuteDeleteAsync<TEntity>(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            // ExecuteDelete 由 EF Core 翻译为数据库端 DELETE，不加载实体，规避大字段（BLOB/长文本）的整行加载
            return await _context.Set<TEntity>().Where(predicate).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<int> ExecuteSqlAsync(string sql, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sql);
            return await _context.Database.ExecuteSqlRawAsync(sql, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            if (IsDisposed)
            {
                return;
            }
            _context.Dispose();
            base.Dispose();
        }

        /// <inheritdoc />
        public override async ValueTask DisposeAsync()
        {
            if (IsDisposed)
            {
                return;
            }
            await _context.DisposeAsync().ConfigureAwait(false);
            base.Dispose();
        }
    }
}
