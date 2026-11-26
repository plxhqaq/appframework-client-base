using AppFramework.Data.Abstractions;
using AppFramework.Data.EF.System;
using AppFramework.Data.UnitOfWork;

namespace AppFramework.Data.EF.UnitOfWork
{
    /// <summary>
    /// 系统库（用户/角色/登录设置）的工作单元工厂。每次 <see cref="Create"/> 都新建一个
    /// <see cref="SystemDbContext"/>，因此工厂自身可以安全地注册为单例并被多线程共享。
    /// 与历史库工厂的唯一差别是「造哪个上下文、连哪个库」，其余编排全部复用 <see cref="UnitOfWorkFactoryBase"/>。
    /// </summary>
    public sealed class EfSystemUnitOfWorkFactory : UnitOfWorkFactoryBase, ISystemUnitOfWorkFactory
    {
        private readonly SystemDatabaseConnectionResolver _connectionResolver;
        private readonly IAsyncQueryExecutor _executor;
        private int _initialized; // 0 = not yet, 1 = done

        public EfSystemUnitOfWorkFactory(
            SystemDatabaseConnectionResolver connectionResolver,
            IAsyncQueryExecutor executor,
            ISystemDatabaseInitializer initializer)
        {
            _connectionResolver = connectionResolver ?? throw new ArgumentNullException(nameof(connectionResolver));
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            Initializer = initializer ?? throw new ArgumentNullException(nameof(initializer));
        }

        private ISystemDatabaseInitializer Initializer { get; }

        /// <inheritdoc />
        public override IUnitOfWork Create()
        {
            // 确保系统库只初始化一次（幂等，线程安全）：账号表没建好之前任何用户查询都会失败
            if (Interlocked.CompareExchange(ref _initialized, 1, 0) == 0)
            {
                Initializer.Initialize();
            }
            return new EfUnitOfWork(new SystemDbContext(_connectionResolver), _executor);
        }
    }
}
