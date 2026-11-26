namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 数据库事务抽象，避免上层直接依赖具体 ORM 的事务类型
    /// </summary>
    public interface IDatabaseTransaction : IDisposable
    {
        /// <summary>
        /// 提交事务
        /// </summary>
        void Commit();

        /// <summary>
        /// 异步提交事务
        /// </summary>
        Task CommitAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 回滚事务
        /// </summary>
        void Rollback();

        /// <summary>
        /// 异步回滚事务
        /// </summary>
        Task RollbackAsync(CancellationToken cancellationToken = default);
    }
}
