using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AppFramework.Data.EF.Interceptors
{
    /// <summary>
    /// SQLite 连接打开后自动执行 PRAGMA 调优语句：
    /// busy_timeout=5000（遇 SQLITE_BUSY 等待最多 5 秒而非立即抛异常；必须排第一 ——
    /// 系统库被多个分支进程共用，切 journal_mode 本身也可能遇到别的连接持锁）、
    /// journal_mode=WAL（提高并发读写性能）、synchronous=NORMAL（减少 fsync 开销同时保持安全）、
    /// cache_size=-64000（约 64MB 页缓存，优化大表查询；须用 PRAGMA 而非连接串关键字）。
    /// </summary>
    public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
    {
        private const string PragmaStatements =
            "PRAGMA busy_timeout=5000;" +
            "PRAGMA journal_mode=WAL;" +
            "PRAGMA synchronous=NORMAL;" +
            "PRAGMA cache_size=-64000;";

        /// <inheritdoc />
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            ExecutePragmas(connection);
        }

        /// <inheritdoc />
        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            ExecutePragmas(connection);
            return Task.CompletedTask;
        }

        private static void ExecutePragmas(DbConnection connection)
        {
            // 仅对 SQLite 连接执行，避免误操作到其他数据库提供程序
            if (!string.Equals(connection.GetType().Namespace, "Microsoft.Data.Sqlite", StringComparison.Ordinal)
                && !connection.GetType().Name.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            using DbCommand command = connection.CreateCommand();
            command.CommandText = PragmaStatements;
            command.ExecuteNonQuery();
        }
    }
}
