using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Utils;
using AppFramework.Data.EF.Interceptors;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.EF
{
    /// <summary>
    /// 根据配置系统中的 <see cref="ConnectionSettings"/> 选择数据库提供程序并配置连接。
    /// 每次创建 DbContext 时都会重新读取配置，因此修改 ConnectionSettings.json 后新建的连接即用新配置。
    /// </summary>
    public sealed class DatabaseConnectionResolver
    {
        private static readonly SqlitePragmaInterceptor SqliteInterceptor = new();

        private readonly IConfigManager? _configManager;

        public DatabaseConnectionResolver(IConfigManager? configManager = null)
        {
            _configManager = configManager;
        }

        /// <summary>
        /// 解析当前生效的连接设置。未注册配置服务时返回默认设置
        /// </summary>
        public ConnectionSettings ResolveSettings()
        {
            return _configManager?.Get<ConnectionSettings>() ?? new ConnectionSettings();
        }

        /// <summary>
        /// 按数据库类型配置 <see cref="DbContextOptionsBuilder"/>
        /// </summary>
        /// <exception cref="NotSupportedException">配置了尚未支持的数据库类型时抛出</exception>
        public void Configure(DbContextOptionsBuilder optionsBuilder)
        {
            ConnectionSettings settings = ResolveSettings();
            string connectionString = settings.DatabaseConnectionString;

            switch (settings.DatabaseType)
            {
                case DatabaseType.Sqlite:
                    // 连接串可能含 %APPROOT% 占位符（默认历史记录库落在应用根旁），连库前实时展开。
                    string sqliteConnectionString = AppPathPlaceholder.ResolveConnectionString(connectionString);
                    EnsureSqliteDirectoryExists(sqliteConnectionString);
                    optionsBuilder.UseSqlite(sqliteConnectionString);
                    // 页缓存等调优经 SqlitePragmaInterceptor 用 PRAGMA 设置（Connection String 不支持 Cache Size 关键字）
                    optionsBuilder.AddInterceptors(SqliteInterceptor);
                    break;

                default:
                    throw new NotSupportedException(string.Format(LanguageManager.Instance["EXC_UnsupportedDbType"], settings.DatabaseType));
            }
        }

        /// <summary>
        /// SQLite 不会自动创建数据库文件所在目录，此处在连接前确保目录存在。
        /// 按分号拆分连接串再匹配键名，避免旧实现直接用固定长度截取导致的误判。
        /// </summary>
        private static void EnsureSqliteDirectoryExists(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                return;
            }

            foreach (string segment in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int separatorIndex = segment.IndexOf('=');
                if (separatorIndex <= 0)
                {
                    continue;
                }
                if (!segment[..separatorIndex].Trim().Equals("Data Source", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string dataSource = segment[(separatorIndex + 1)..].Trim().Trim('"', '\'');
                if (dataSource.Length == 0 || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                string? directory = Path.GetDirectoryName(dataSource);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                return;
            }
        }
    }
}
