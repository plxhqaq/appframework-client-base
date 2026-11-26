using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Hash;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Abstractions;
using AppFramework.Data.EF;
using AppFramework.Data.EF.Initialization;
using AppFramework.Data.EF.Query;
using AppFramework.Data.EF.Seeding;
using AppFramework.Data.EF.System;
using AppFramework.Data.EF.UnitOfWork;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Client.Tests.Data
{
    /// <summary>
    /// 阶段 A3/A4/A5 护栏：历史库与系统库<b>物理分离</b>。
    /// <list type="bullet">
    /// <item>历史库迁移只建 <c>HistoryRecords/HistoryRecordDatas/StatisticsCounters/StatisticsDailyBuckets</c>，不得出现 Sys* 表；</item>
    /// <item>系统库迁移只建 <c>SysRoles/SysUsers/SysLoginSettings</c>，不得出现历史表；</item>
    /// <item>系统库初始化 = 建表 + 三个播种器，且二次调用幂等；</item>
    /// <item><see cref="SysUserService"/> 只读写系统库（注入的是 <see cref="ISystemUnitOfWorkFactory"/>）。</item>
    /// </list>
    /// 全部指向临时目录，绝不触碰真实的 <c>%LocalAppData%\AppFramework\System\AppSystem.db</c>。
    /// </summary>
    public sealed class DatabaseSplitTests : IDisposable
    {
        private readonly string _rootDir;
        private readonly string _historyDbPath;
        private readonly string _systemDbPath;
        private readonly string _configDir;

        public DatabaseSplitTests()
        {
            _rootDir = Path.Combine(Path.GetTempPath(), "afc-dbsplit-" + Guid.NewGuid().ToString("N"));
            _configDir = Path.Combine(_rootDir, "Config");
            Directory.CreateDirectory(_rootDir);
            _historyDbPath = Path.Combine(_rootDir, "Data", "Database", "AppDataBase.db");
            _systemDbPath = Path.Combine(_rootDir, "System", "AppSystem.db");
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_rootDir))
                {
                    Directory.Delete(_rootDir, recursive: true);
                }
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响测试结论。
            }
        }

        // ===== ① 历史库：迁移只建四张历史/统计表 =====

        [Fact]
        public void HistoryDatabase_MigratesOnlyHistoryTables()
        {
            using ConfigManager configManager = CreateConfigManager();
            DatabaseConnectionResolver resolver = new(configManager);
            EfDatabaseInitializer initializer = new(
                resolver, new NullAppLogger(), new EfAsyncQueryExecutor(), Array.Empty<IDatabaseSeeder>());

            initializer.Initialize();

            List<string> tables = ReadTableNames(_historyDbPath);
            Assert.Contains("HistoryRecords", tables);
            Assert.Contains("HistoryRecordDatas", tables);
            Assert.Contains("StatisticsCounters", tables);
            Assert.Contains("StatisticsDailyBuckets", tables);
            // 账号数据绝不能跟着安装目录走：历史库里连 Sys* 表都不该存在
            Assert.DoesNotContain(tables, name => name.StartsWith("Sys", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void HistoryContextModel_HasNoSystemEntities()
        {
            using AppDbContext context = new(
                new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options);

            IReadOnlyList<Type> entityTypes = context.Model.GetEntityTypes().Select(e => e.ClrType).ToList();
            Assert.Contains(typeof(AppFramework.Entity.History.HistoryRecord), entityTypes);
            Assert.DoesNotContain(entityTypes,
                type => type.Namespace?.StartsWith("AppFramework.Entity.SysUserManage", StringComparison.Ordinal) == true);
        }

        // ===== ② 系统库：迁移只建三张 Sys 表，播种成功且幂等 =====

        [Fact]
        public void SystemContextModel_HasNoHistoryEntities()
        {
            using SystemDbContext context = new(
                new DbContextOptionsBuilder<SystemDbContext>().UseSqlite("Data Source=:memory:").Options);

            IReadOnlyList<Type> entityTypes = context.Model.GetEntityTypes().Select(e => e.ClrType).ToList();
            Assert.Contains(typeof(SysUser), entityTypes);
            Assert.DoesNotContain(entityTypes,
                type => type.Namespace?.StartsWith("AppFramework.Entity.History", StringComparison.Ordinal) == true);
        }

        [Fact]
        public void SystemDatabase_MigratesAndSeeds_IsIdempotentOnSecondRun()
        {
            SystemDatabaseInitializer initializer = CreateSystemInitializer();

            initializer.Initialize();

            List<string> tables = ReadTableNames(_systemDbPath);
            Assert.Contains("SysRoles", tables);
            Assert.Contains("SysUsers", tables);
            Assert.Contains("SysLoginSettings", tables);
            Assert.DoesNotContain(tables, name => name.StartsWith("History", StringComparison.OrdinalIgnoreCase));

            // 播种结果：四个内置角色、三个内置用户（admin/操作员/匿名）、一条登录设置
            using (SystemDbContext context = CreateSystemContext())
            {
                Assert.Equal(4, context.SysRoles.Count());
                Assert.Equal(3, context.SysUsers.Count());
                Assert.Single(context.SysLoginSettings);

                SysUser admin = context.SysUsers.Single(u => u.UserName == SysAutoCreatedManager.AdminUserName);
                Assert.True(admin.IsEnable);
                Assert.Equal(SysAutoCreatedManager.AdminRoleName,
                    context.SysRoles.Single(r => r.SysRoleId == admin.SysRoleId).RoleName);
            }

            // 二次初始化：幂等（不重复插入角色/用户/设置）
            initializer.Initialize();
            initializer.Reseed();

            using SystemDbContext recheck = CreateSystemContext();
            Assert.Equal(4, recheck.SysRoles.Count());
            Assert.Equal(3, recheck.SysUsers.Count());
            Assert.Single(recheck.SysLoginSettings);
        }

        // ===== ③ SysUserService 只读写系统库 =====

        [Fact]
        public void SysUserService_ReadsAndWritesSystemLibrary()
        {
            // 密码验证委托由组合根注入；测试里直接绑定真实的 Argon2 实现（验完恢复原值，不污染其它用例）
            Func<string, byte[], byte[], bool> originalVerifier = EntityStatics.PasswordVerifier;
            EntityStatics.PasswordVerifier = Argon2Helper.VerifyPassword;
            try
            {
                AssertSysUserServiceUsesSystemLibrary();
            }
            finally
            {
                EntityStatics.PasswordVerifier = originalVerifier;
            }
        }

        private void AssertSysUserServiceUsesSystemLibrary()
        {
            SystemDatabaseInitializer initializer = CreateSystemInitializer();
            SystemDatabaseConnectionResolver resolver = new(_systemDbPath);
            EfSystemUnitOfWorkFactory factory = new(resolver, new EfAsyncQueryExecutor(), initializer);
            SysUserService service = new(factory, initializer);

            // 查询：播种的账号全部来自系统库
            ServiceOperateResult<List<SysUserDto>> query = service.QuerySysUsers();
            Assert.True(query.IsSuccess, query.Message);
            Assert.Contains(query.Data, user => user.UserName == SysAutoCreatedManager.AdminUserName);

            // 管理员密码约定为「用户名的哈希」，播种器保证可登录
            ServiceOperateResult<bool> verify = service.VerifySysUser(
                SysAutoCreatedManager.AdminUserName, SysAutoCreatedManager.AdminUserName, out SysUserDto? adminDto);
            Assert.True(verify.IsSuccess, verify.Message);
            Assert.True(verify.Data);
            Assert.NotNull(adminDto);

            // 写入：新用户必须落在系统库文件里（用原生连接直查，绕过服务与 EF 变更跟踪）
            SysRole operatorRole = service.QuerySysRoles().Data.Single(
                role => role.RoleName == SysAutoCreatedManager.OperatorRoleName);
            SysUserDto newUser = new()
            {
                SysUserId = Guid.NewGuid(),
                SysRole = operatorRole,
                UserName = "probe-user",
                Password = [],
                PasswordSalt = [],
                IsEnable = true,
            };
            ServiceOperateResult<int> insert = service.InsertSysUsers([newUser]);
            Assert.True(insert.IsSuccess, insert.Message);

            Assert.Equal(1, ScalarCount(_systemDbPath,
                $"SELECT COUNT(*) FROM SysUsers WHERE UserName = 'probe-user'"));
        }

        // ===== 辅助 =====

        private ConfigManager CreateConfigManager()
        {
            ConfigManager manager = new(new ConfigOptions
            {
                BaseDirectory = _configDir,
                EnableFileWatcher = false,
                Indented = true,
            });
            manager.Set(new ConnectionSettings
            {
                DatabaseType = DatabaseType.Sqlite,
                DatabaseConnectionString = "Data Source=" + _historyDbPath,
            });
            return manager;
        }

        private SystemDatabaseInitializer CreateSystemInitializer()
        {
            return new SystemDatabaseInitializer(
                new SystemDatabaseConnectionResolver(_systemDbPath),
                new NullAppLogger(),
                new EfAsyncQueryExecutor(),
                [new SysRoleSeeder(), new SysUserSeeder(), new SysLoginSettingSeeder()]);
        }

        private SystemDbContext CreateSystemContext()
        {
            return new SystemDbContext(
                new DbContextOptionsBuilder<SystemDbContext>().UseSqlite("Data Source=" + _systemDbPath).Options);
        }

        private static List<string> ReadTableNames(string dbPath)
        {
            using SqliteConnection connection = new("Data Source=" + dbPath);
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";
            using SqliteDataReader reader = command.ExecuteReader();
            List<string> names = [];
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }
            return names;
        }

        private static long ScalarCount(string dbPath, string sql)
        {
            using SqliteConnection connection = new("Data Source=" + dbPath);
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar());
        }

        /// <summary>
        /// 初始化器只依赖 <see cref="IAppLogger"/> 的写入面；测试不落盘、只吞掉日志。
        /// </summary>
        private sealed class NullAppLogger : IAppLogger
        {
            public int MaxLogEntries { get; set; }

            // 测试不订阅日志事件；显式空 add/remove 避免「事件从未触发」编译警告
            public event EventHandler<LogEntry>? LogEntryAdded
            {
                add { }
                remove { }
            }

            public event EventHandler? LogEntryCleared
            {
                add { }
                remove { }
            }

            public void Log(LogLevel level, string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Verbose(string message, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Debug(string message, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Info(string message, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Warn(string message, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Error(string message, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Error(string message, Exception? exception, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Error(Exception exception, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public void Fatal(string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System)
            {
            }

            public bool IsEnabled(LogLevel level) => false;

            public IReadOnlyList<LogEntry> GetLogEntries() => [];

            public void ClearLogs()
            {
            }

            public Task<bool> ExportLogsAsync(string filePath, LogExportFormat format = LogExportFormat.Text)
                => Task.FromResult(false);

            public void Dispose()
            {
            }
        }
    }
}
