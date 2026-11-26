using System.Security.Cryptography;
using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Abstractions;
using AppFramework.Data.EF.UnitOfWork;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Data.EF.System
{
    /// <summary>
    /// 系统库初始化器：迁移建表 + 按 <see cref="IDatabaseSeeder.Order"/> 依次执行系统播种器。
    /// 与历史库初始化器 <see cref="Initialization.EfDatabaseInitializer"/> 分开注册、各管一个库：
    /// 历史库初始化器<b>不得</b>注入 Sys 播种器（历史库没有 Sys* 表，播种必然查询失败）。
    /// 幂等：系统库位置固定，进程内只真正执行一次；播种器本身也要求幂等。
    /// <para>
    /// 跨进程：系统库被同机多个安装分支共用，而分支是独立进程（进程内 <see cref="SemaphoreSlim"/> 管不到）。
    /// 两个分支同时首次启动时，迁移建表与播种会并发（先查后插的播种器可能重复插入），
    /// 故在迁移+播种外层加一个按连接串命名的全局互斥体，串行化首次初始化。
    /// </para>
    /// </summary>
    public sealed class SystemDatabaseInitializer : ISystemDatabaseInitializer
    {
        /// <summary>日志来源标识（与历史库共用，便于「数据库」分类下统一检索）。</summary>
        public const string LogSource = "Database";

        /// <summary>跨进程初始化锁名前缀（Local\ 命名空间 = 当前 Windows 会话；同一用户的多分支才共享系统库）。</summary>
        private const string CrossProcessLockPrefix = @"Local\AppFramework-SystemDb-Init-";

        /// <summary>等待另一进程完成初始化的上限；建表+播种在秒级完成，60 秒足以覆盖慢盘首启。</summary>
        private static readonly TimeSpan CrossProcessLockTimeout = TimeSpan.FromSeconds(60);

        private readonly SystemDatabaseConnectionResolver _connectionResolver;
        private readonly IAppLogger _logger;
        private readonly IAsyncQueryExecutor _executor;
        private readonly ISystemDatabaseSeeder[] _seeders;
        private readonly SemaphoreSlim _gate = new(1, 1);

        private string? _initializedKey;

        public SystemDatabaseInitializer(
            SystemDatabaseConnectionResolver connectionResolver,
            IAppLogger logger,
            IAsyncQueryExecutor executor,
            IEnumerable<ISystemDatabaseSeeder> seeders)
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
            string connectionKey = _connectionResolver.ConnectionString;
            if (_initializedKey == connectionKey)
            {
                return;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_initializedKey == connectionKey)
                {
                    return;
                }

                using IDisposable? crossProcessLock = AcquireCrossProcessLock(connectionKey);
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

        /// <summary>
        /// 取系统库初始化的跨进程锁：成功返回释放器；锁不可用（权限/平台限制）时记 Warn 并降级为无锁，
        /// 不因加锁失败阻断启动。等锁超时则抛 <see cref="TimeoutException"/>——宁可本次失败重试，
        /// 也不要在另一进程建表/播种未完成时并发写同一个库。
        /// </summary>
        private IDisposable? AcquireCrossProcessLock(string connectionKey)
        {
            string name = CrossProcessLockPrefix
                + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connectionKey)))[..16];

            Mutex? mutex = null;
            try
            {
                mutex = new Mutex(initiallyOwned: false, name);
                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(CrossProcessLockTimeout);
                }
                catch (AbandonedMutexException)
                {
                    // 前一个持有者（另一分支）建库中途退出：锁已归本进程，继续初始化即可
                    acquired = true;
                }

                if (!acquired)
                {
                    throw new TimeoutException(
                        $"等待系统库初始化锁超时（{CrossProcessLockTimeout.TotalSeconds:0} 秒）：另一个分支/实例正在初始化同一个系统库。");
                }

                return new MutexReleaser(mutex);
            }
            catch (TimeoutException)
            {
                mutex?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                mutex?.Dispose();
                _logger.Warn($"无法创建系统库跨进程初始化锁（降级为无锁初始化）：{ex.Message}", LogSource, category: LogCategory.Data);
                return null;
            }
        }

        /// <summary>释放跨进程初始化锁；Release 失败（未持有）只吞掉，不能影响初始化结果。</summary>
        private sealed class MutexReleaser(Mutex mutex) : IDisposable
        {
            public void Dispose()
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
                finally
                {
                    mutex.Dispose();
                }
            }
        }

        private async Task EnsureDatabaseCreatedAsync(CancellationToken cancellationToken)
        {
            try
            {
                await using SystemDbContext context = new(_connectionResolver);
                await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                _logger.Info($"系统库已就绪：{_connectionResolver.DatabaseFilePath}", LogSource, category: LogCategory.Data);
            }
            catch (Exception ex)
            {
                _logger.Error(string.Format(LanguageManager.Instance["LOG_DbInitFailed"], "System"), ex, LogSource, category: LogCategory.Data);
                throw;
            }
        }

        /// <summary>
        /// 按 <see cref="IDatabaseSeeder.Order"/> 依次执行播种器，每个执行完立即提交，
        /// 使后一个播种器能查到前一个写入的数据（用户播种器需要角色主键）。
        /// </summary>
        private async Task RunSeedersAsync(CancellationToken cancellationToken)
        {
            if (_seeders.Length == 0)
            {
                return;
            }

            await using EfUnitOfWork unitOfWork = new(new SystemDbContext(_connectionResolver), _executor);
            foreach (ISystemDatabaseSeeder seeder in _seeders)
            {
                try
                {
                    await seeder.SeedAsync(unitOfWork, cancellationToken).ConfigureAwait(false);
                    await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    // 逐项只留 Debug：正常启动时它们每次都是同一句话，汇总信息在循环末统一给一条
                    _logger.Debug(string.Format(LanguageManager.Instance["LOG_SeedReady"], seeder.Name), LogSource, category: LogCategory.Data);
                }
                catch (Exception ex)
                {
                    _logger.Error(string.Format(LanguageManager.Instance["LOG_SeedWriteFail"], seeder.Name), ex, LogSource, category: LogCategory.Data);
                    throw;
                }
            }

            // 汇总一条：现场只需知道「种子数据齐了」，具体哪几项属 Debug 级细节
            _logger.Info(
                string.Format(LanguageManager.Instance["LOG_SeedReady"], string.Join("、", _seeders.Select(s => s.Name))),
                LogSource,
                category: LogCategory.Data);
        }
    }
}
