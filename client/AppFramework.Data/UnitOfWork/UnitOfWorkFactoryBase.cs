using AppFramework.Data.Abstractions;

namespace AppFramework.Data.UnitOfWork
{
    /// <summary>
    /// 工作单元工厂抽象基类。实现了「创建工作单元 → 执行 → 提交 → 释放」的通用编排，
    /// 具体 ORM 的子类只需实现 <see cref="Create"/>。
    /// </summary>
    public abstract class UnitOfWorkFactoryBase : IUnitOfWorkFactory
    {
        /// <inheritdoc />
        public abstract IUnitOfWork Create();

        /// <inheritdoc />
        public void Execute(Action<IUnitOfWork> action)
        {
            ArgumentNullException.ThrowIfNull(action);

            using IUnitOfWork unitOfWork = Create();
            action(unitOfWork);
            unitOfWork.SaveChanges();
        }

        /// <inheritdoc />
        public T Execute<T>(Func<IUnitOfWork, T> func)
        {
            ArgumentNullException.ThrowIfNull(func);

            using IUnitOfWork unitOfWork = Create();
            T result = func(unitOfWork);
            unitOfWork.SaveChanges();
            return result;
        }

        /// <inheritdoc />
        public async Task ExecuteAsync(Func<IUnitOfWork, Task> action, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(action);

            await using IUnitOfWork unitOfWork = Create();
            await action(unitOfWork).ConfigureAwait(false);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<T> ExecuteAsync<T>(Func<IUnitOfWork, Task<T>> func, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(func);

            await using IUnitOfWork unitOfWork = Create();
            T result = await func(unitOfWork).ConfigureAwait(false);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
    }
}
