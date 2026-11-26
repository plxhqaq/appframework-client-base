namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// SQLite 数据库维护操作（VACUUM、WAL checkpoint 等）。
    /// 与 IUnitOfWork 分离，避免通用工作单元接口耦合特定数据库引擎。
    /// </summary>
    public interface ISqliteMaintenanceOperations
    {
        /// <summary>
        /// 执行原生 SQL（仅限数据库维护场景，如 SQLite 的 VACUUM）。返回受影响行数。
        /// </summary>
        /// <param name="sql">原生 SQL 语句</param>
        Task<int> ExecuteSqlAsync(string sql, CancellationToken cancellationToken = default);
    }
}
