using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Abstractions;
using AppFramework.Data.EF.UnitOfWork;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.EF.Initialization
{
    /// <summary>
    /// 基于 EF Core 的数据库初始化器，负责编排「迁移建库」与「写入种子数据」。
    /// 初始化按连接配置做幂等：同一连接只真正执行一次；
    /// 运行时修改 ConnectionSettings.json 切换数据库后，下一次创建工作单元会自动对新库重新初始化。
    /// </summary>
    public sealed class EfDatabaseInitializer : IDatabaseInitializer
    {
        /// <summary>
        /// 日志来源标识
        /// </summary>
        public const string LogSource = "Database";

        private readonly DatabaseConnectionResolver _connectionResolver;
        private readonly IAppLogger _logger;
        private readonly IAsyncQueryExecutor _executor;
        private readonly IDatabaseSeeder[] _seeders;
        private readonly SemaphoreSlim _gate = new(1, 1);

        private string? _initializedKey;

        public EfDatabaseInitializer(
            DatabaseConnectionResolver connectionResolver,
            IAppLogger logger,
            IAsyncQueryExecutor executor,
            IEnumerable<IDatabaseSeeder> seeders)
        {
            _connectionResolver = connectionResolver ?? throw new ArgumentNullException(nameof(connectionResolver));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            _seeders = seeders?.OrderBy(seeder => seeder.Order).ToArray() ?? throw new ArgumentNullException(nameof(seeders));
        }

        /// <inheritdoc />
        public bool IsInitialized => _initializedKey is not null;

        /// <inheritdoc />
        public void Initialize()
        {
            // 内部全程使用 ConfigureAwait(false)，此处同步等待不会造成死锁
            InitializeAsync().GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            string connectionKey = ResolveConnectionKey();
            if (_initializedKey == connectionKey)
            {
                return;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // 等锁期间连接配置可能已被修改，重新取一次
                connectionKey = ResolveConnectionKey();
                if (_initializedKey == connectionKey)
                {
                    return;
                }

                await EnsureDatabaseCreatedAsync(cancellationToken).ConfigureAwait(false);
                await RunSeedersAsync(cancellationToken).ConfigureAwait(false);

                _initializedKey = connectionKey;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <inheritdoc />
        public void Reseed()
        {
            ReseedAsync().GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public async Task ReseedAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await RunSeedersAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task EnsureDatabaseCreatedAsync(CancellationToken cancellationToken)
        {
            ConnectionSettings settings = _connectionResolver.ResolveSettings();
            try
            {
                await using AppDbContext context = new(_connectionResolver);
                // C3: 使用 EF Migrations 取代 EnsureCreated，单一 InitialSchema 迁移建库建表
                await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                _logger.Info(string.Format(LanguageManager.Instance["LOG_DbReady"], settings.DatabaseType), LogSource, category: LogCategory.Data);
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["LOG_DbInitFailed"], settings.DatabaseType), ex, LogSource, category: LogCategory.Data);
                throw;
            }
        }

        /// <summary>
        /// 按 <see cref="IDatabaseSeeder.Order"/> 依次执行播种器，每个执行完立即提交，
        /// 使后一个播种器能查到前一个写入的数据（例如用户播种器需要角色主键）。
        /// 播种器均为幂等实现，因此逐个提交不会因中断而留下重复数据。
        /// </summary>
        private async Task RunSeedersAsync(CancellationToken cancellationToken)
        {
            if (_seeders.Length == 0)
            {
                return;
            }

            await using EfUnitOfWork unitOfWork = new(new AppDbContext(_connectionResolver), _executor);
            foreach (IDatabaseSeeder seeder in _seeders)
            {
                try
                {
                    await seeder.SeedAsync(unitOfWork, cancellationToken).ConfigureAwait(false);
                    await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    _logger.Debug(string.Format(LanguageManager.Instance["LOG_SeedReady"], seeder.Name), LogSource, category: LogCategory.Data);
                }
                catch (Exception ex)
                {
                    _logger.Error(string.Format(LanguageManager.Instance["LOG_SeedWriteFail"], seeder.Name), ex, LogSource, category: LogCategory.Data);
                    throw;
                }
            }
        }

        private string ResolveConnectionKey()
        {
            ConnectionSettings settings = _connectionResolver.ResolveSettings();
            return $"{settings.DatabaseType}|{settings.DatabaseConnectionString}";
        }
    }
}
