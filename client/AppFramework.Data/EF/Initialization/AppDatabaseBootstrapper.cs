using AppFramework.Data.Abstractions;

namespace AppFramework.Data.EF.Initialization
{
    /// <summary>
    /// <see cref="IAppDatabaseBootstrapper"/> 的默认实现。
    /// 顺序固定为「系统库 → 历史库」：账号/角色是登录与权限判定的前提，先有账号再谈业务数据；
    /// 且历史库初始化不依赖系统库，顺序反了也不会错，但固定顺序让日志与故障定位有确定形态。
    /// 研发阶段不做任何旧数据迁移（不复制、不备份、不删表）——旧库由研发/测试机手工删除。
    /// </summary>
    public sealed class AppDatabaseBootstrapper : IAppDatabaseBootstrapper
    {
        private readonly ISystemDatabaseInitializer _systemInitializer;
        private readonly IDatabaseInitializer _historyInitializer;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private bool _initialized;

        public AppDatabaseBootstrapper(
            ISystemDatabaseInitializer systemInitializer,
            IDatabaseInitializer historyInitializer)
        {
            _systemInitializer = systemInitializer ?? throw new ArgumentNullException(nameof(systemInitializer));
            _historyInitializer = historyInitializer ?? throw new ArgumentNullException(nameof(historyInitializer));
        }

        /// <inheritdoc />
        public bool IsInitialized => _initialized;

        /// <inheritdoc />
        public void Initialize()
        {
            // 内部全程使用 ConfigureAwait(false)，同步等待不会死锁（与各初始化器同口径）
            InitializeAsync().GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_initialized)
                {
                    return;
                }

                await _systemInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
                await _historyInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);

                // 成功后才置位：失败时保持未初始化，下一次调用会重试（而不是静默跳过）
                _initialized = true;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
