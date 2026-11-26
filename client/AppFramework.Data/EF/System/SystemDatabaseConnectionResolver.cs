using AppFramework.Core.Utils;
using AppFramework.Data.EF.Interceptors;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.EF.System
{
    /// <summary>
    /// 系统库（用户/角色/登录设置）连接解析。位置固定为
    /// <c>%LocalAppData%\AppFramework\System\AppSystem.db</c>：每个 Windows 用户一套账号，
    /// 因此<b>不</b>进应用根 <c>{app}\Data</c> —— 卸载只删应用目录，账号必须留下。
    /// 与历史库不同，这里没有任何可配置项：账号数据一旦跟着安装目录走，换目录/卸载就会丢账号。
    /// </summary>
    public sealed class SystemDatabaseConnectionResolver
    {
        private static readonly SqlitePragmaInterceptor SqliteInterceptor = new();

        private readonly string? _databaseFilePathOverride;

        /// <summary>
        /// 默认使用 <see cref="AppPathPlaceholder.SystemDatabaseFilePath"/>（<c>%LocalAppData%\AppFramework\System\AppSystem.db</c>）。
        /// 可选参数仅用于测试隔离，生产 DI 注册不传该参数（取默认值）。
        /// </summary>
        public SystemDatabaseConnectionResolver(string? databaseFilePath = null)
        {
            _databaseFilePathOverride = string.IsNullOrWhiteSpace(databaseFilePath) ? null : databaseFilePath;
        }

        /// <summary>系统库文件的绝对路径。</summary>
        public string DatabaseFilePath => _databaseFilePathOverride ?? AppPathPlaceholder.SystemDatabaseFilePath;

        /// <summary>系统库连接串（Data Source 绝对路径，无占位符）。</summary>
        public string ConnectionString => "Data Source=" + DatabaseFilePath;

        /// <summary>
        /// 配置 <see cref="DbContextOptionsBuilder"/>：目录不存在时先建（SQLite 不会自动建目录）。
        /// </summary>
        public void Configure(DbContextOptionsBuilder optionsBuilder)
        {
            ArgumentNullException.ThrowIfNull(optionsBuilder);

            string? directory = Path.GetDirectoryName(DatabaseFilePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            optionsBuilder.UseSqlite(ConnectionString);
            // 与历史库同一套 PRAGMA 调优（WAL/busy_timeout/页缓存）
            optionsBuilder.AddInterceptors(SqliteInterceptor);
        }
    }
}
