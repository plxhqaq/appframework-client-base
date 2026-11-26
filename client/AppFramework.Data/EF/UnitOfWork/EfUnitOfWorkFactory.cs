using AppFramework.Data.Abstractions;
using AppFramework.Data.UnitOfWork;

namespace AppFramework.Data.EF.UnitOfWork
{
    /// <summary>
    /// 基于 EF Core 的工作单元工厂。每次 <see cref="Create"/> 都新建一个 <see cref="AppDbContext"/>，
    /// 因此工厂自身可以安全地注册为单例并被多线程共享。
    /// </summary>
    public sealed class EfUnitOfWorkFactory : UnitOfWorkFactoryBase
    {
        private readonly DatabaseConnectionResolver _connectionResolver;
        private readonly IAsyncQueryExecutor _executor;
        private int _initialized; // 0 = not yet, 1 = done

        public EfUnitOfWorkFactory(
            DatabaseConnectionResolver connectionResolver,
            IAsyncQueryExecutor executor,
            IDatabaseInitializer initializer)
        {
            _connectionResolver = connectionResolver ?? throw new ArgumentNullException(nameof(connectionResolver));
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            Initializer = initializer ?? throw new ArgumentNullException(nameof(initializer));
        }

        private IDatabaseInitializer Initializer { get; }

        /// <inheritdoc />
        public override IUnitOfWork Create()
        {
            // 确保数据库只初始化一次（幂等，线程安全）
            if (Interlocked.CompareExchange(ref _initialized, 1, 0) == 0)
            {
                Initializer.Initialize();
            }
            return new EfUnitOfWork(new AppDbContext(_connectionResolver), _executor);
        }
    }
}
