namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 工作单元工厂。每次调用 <see cref="Create"/> 都会新建一个独立的数据库上下文，
    /// 因此工厂本身可以安全地注册为单例并被多线程共享——
    /// 这正是替代「全局共用一个 DbContext」旧做法的关键。
    /// </summary>
    public interface IUnitOfWorkFactory
    {
        /// <summary>
        /// 创建一个工作单元。调用方负责释放
        /// </summary>
        IUnitOfWork Create();

        /// <summary>
        /// 在一个自动管理的工作单元中执行操作，正常结束时提交、异常时放弃修改并释放
        /// </summary>
        void Execute(Action<IUnitOfWork> action);

        /// <summary>
        /// 在一个自动管理的工作单元中执行操作并返回结果
        /// </summary>
        T Execute<T>(Func<IUnitOfWork, T> func);

        /// <summary>
        /// <see cref="Execute(Action{IUnitOfWork})"/> 的异步版本
        /// </summary>
        Task ExecuteAsync(Func<IUnitOfWork, Task> action, CancellationToken cancellationToken = default);

        /// <summary>
        /// <see cref="Execute{T}(Func{IUnitOfWork, T})"/> 的异步版本
        /// </summary>
        Task<T> ExecuteAsync<T>(Func<IUnitOfWork, Task<T>> func, CancellationToken cancellationToken = default);
    }
}
