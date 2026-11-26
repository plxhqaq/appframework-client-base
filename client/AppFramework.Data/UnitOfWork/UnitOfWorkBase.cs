using System.Linq.Expressions;
using AppFramework.Data.Abstractions;

namespace AppFramework.Data.UnitOfWork
{
    /// <summary>
    /// 工作单元抽象基类。负责按实体类型缓存仓储实例，
    /// 具体 ORM 的子类只需实现仓储创建、提交与事务。
    /// 工作单元本身不是线程安全的：一个工作单元对应一个数据库上下文，应由单个逻辑操作独占使用。
    /// </summary>
    public abstract class UnitOfWorkBase : IUnitOfWork
    {
        private readonly Dictionary<Type, object> _repositories = new();
        private bool _disposed;

        /// <summary>
        /// 是否已释放，供子类在释放后跳过清理动作
        /// </summary>
        protected bool IsDisposed => _disposed;

        /// <inheritdoc />
        public IRepository<TEntity> Repository<TEntity>() where TEntity : class
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_repositories.TryGetValue(typeof(TEntity), out object? existing))
            {
                return (IRepository<TEntity>)existing;
            }

            IRepository<TEntity> repository = CreateRepository<TEntity>();
            _repositories[typeof(TEntity)] = repository;
            return repository;
        }

        /// <inheritdoc />
        public IQueryable<TEntity> Query<TEntity>() where TEntity : class
        {
            return Repository<TEntity>().Query;
        }

        /// <summary>
        /// 创建指定实体的仓储，由具体 ORM 实现
        /// </summary>
        /// <typeparam name="TEntity">实体类型</typeparam>
        protected abstract IRepository<TEntity> CreateRepository<TEntity>() where TEntity : class;

        /// <inheritdoc />
        public abstract bool HasChanges { get; }

        /// <inheritdoc />
        public abstract int SaveChanges();

        /// <inheritdoc />
        public abstract Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

        /// <inheritdoc />
        public abstract IDatabaseTransaction BeginTransaction();

        /// <inheritdoc />
        public abstract Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

        /// <inheritdoc />
        public abstract Task<int> ExecuteDeleteAsync<TEntity>(Expression<Func<TEntity, bool>> predicate, CancellationToken cancellationToken = default) where TEntity : class;

        /// <inheritdoc />
        public virtual void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _repositories.Clear();
            GC.SuppressFinalize(this);
        }

        /// <inheritdoc />
        public virtual ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
