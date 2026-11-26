using System.Collections.Concurrent;
using System.Globalization;
using AppFramework.Core.Config.DataAccess;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.LogHelper.Service;

namespace AppFramework.Core.Config.Service
{
    /// <summary>
    /// 软件通用配置管理实现。
    /// 配置以 json 文件存储，每个配置类对应一个独立文件；配置缓存在内存中，
    /// 由文件监视器在配置文件被外部修改时使缓存失效，从而实现「仅在文件被修改时同步内存配置」。
    /// 同步与异步方法共用同一套按文件路径划分的信号量，保证「读-改-写」的原子性。
    /// </summary>
    public sealed class ConfigManager : IConfigManager
    {
        /// <summary>日志来源标识：配置读写与外部修改统一归到这个来源下</summary>
        public const string LogSource = "Config";

        private sealed class CacheEntry
        {
            public required Type ConfigType { get; init; }
            public required string FilePath { get; init; }
            public object? Value { get; set; }
            public bool IsStale { get; set; }

            /// <summary>
            /// 加载失败信息。暂存于此，待释放信号量后再触发事件，
            /// 因为信号量不可重入，事件处理器若回调本类会造成死锁
            /// </summary>
            public ConfigLoadFailedEventArgs? PendingFailure { get; set; }
        }

        private static readonly object InstanceSync = new();

        private static ConfigManager? _sharedInstance;

        // D2 可替换门面：null 表示未替换，Instance 回落到框架持有的真实共享实例（惰性默认创建）；
        // 非 null 时为经 SetProvider 顶替的实现（如测试替身）。与 _sharedInstance 分职：
        // 后者是 DI/框架的真实单例，前者只是对外静态访问点的可换外壳。
        private static IConfigManager? _provider;

        private readonly ConfigOptions _options;
        private readonly ConfigPathProvider _paths;
        private readonly ConfigFileStorage _storage;
        private readonly ConfigFileWatcher? _watcher;
        private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileGates = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        /// <summary>
        /// 全局共享实例（<see cref="IConfigManager"/> 契约门面）。默认回落到框架持有的 <see cref="ConfigManager"/>，
        /// 未通过 <see cref="Initialize"/> 指定时按默认选项惰性创建；可经 <see cref="SetProvider"/> 顶替为其它实现。
        /// 该实例由框架持有，调用方不应释放。
        /// </summary>
        public static IConfigManager Instance
        {
            get
            {
                lock (InstanceSync)
                {
                    return _provider ?? (_sharedInstance ??= new ConfigManager());
                }
            }
        }

        /// <summary>
        /// 指定全局共享实例，使静态调用（<see cref="Instance"/>）与依赖注入解析到同一个对象，
        /// 共用同一份内存缓存与文件监视器。通常由 AddConfigManager 扩展方法调用，无需手动调用。
        /// 若此前已惰性创建过共享实例，旧实例会被释放以回收其文件监视器。
        /// </summary>
        public static void Initialize(ConfigManager instance)
        {
            ArgumentNullException.ThrowIfNull(instance);

            lock (InstanceSync)
            {
                ConfigManager? previous = _sharedInstance;
                _sharedInstance = instance;
                // DI 装配为权威来源：清掉任何遗留的测试/临时替身，使 Instance 回到该真实实例
                _provider = null;
                if (previous is not null && !ReferenceEquals(previous, instance))
                {
                    previous.Dispose();
                }
            }
        }

        /// <summary>
        /// D2 测试/装配接缝：将静态门面 <see cref="Instance"/> 顶替为指定 <see cref="IConfigManager"/>；
        /// 传 null 恢复回落框架默认共享实例。与 <see cref="Initialize"/> 分工：Initialize 承接 DI 装配的
        /// 真实 ConfigManager（并回收旧共享实例），本接缝用于以任意实现（含替身）临时顶替，不触发释放逻辑。
        /// </summary>
        public static void SetProvider(IConfigManager? provider)
        {
            lock (InstanceSync)
            {
                _provider = provider;
            }
        }

        /// <summary>
        /// 使用默认存储位置创建配置管理器
        /// </summary>
        public ConfigManager() : this(new ConfigOptions())
        {
        }

        /// <summary>
        /// 使用指定选项创建配置管理器，可通过 <see cref="ConfigOptions.BaseDirectory"/> 自定义存储位置
        /// </summary>
        public ConfigManager(ConfigOptions options)
        {
            _options = options ?? new ConfigOptions();
            _paths = new ConfigPathProvider(_options);
            _storage = new ConfigFileStorage(_options, _paths);
            if (_options.EnableFileWatcher)
            {
                _watcher = new ConfigFileWatcher(_options.WatcherDebounceMilliseconds);
                _watcher.FileChanged += OnConfigFileChanged;
            }
        }

        /// <inheritdoc />
        public string BaseDirectory => _paths.BaseDirectory;

        /// <inheritdoc />
        public string BaseDatabaseDirectory => _paths.BaseDatabaseDirectory;

        /// <inheritdoc />
        public event EventHandler<ConfigChangedEventArgs>? ConfigChanged;

        /// <inheritdoc />
        public event EventHandler<ConfigLoadFailedEventArgs>? ConfigLoadFailed;

        #region 强类型配置：同步

        /// <inheritdoc />
        public T Get<T>(string? path = null) where T : class, new()
        {
            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            // F2/K8：返回深拷贝副本，调用方就地修改不再污染缓存与其他读取方；只读高频路径改用 Peek。
            return WithGate(filePath, () => _storage.Clone(GetCore<T>(entry)));
        }

        /// <inheritdoc />
        public TResult Peek<T, TResult>(Func<T, TResult> reader, string? path = null) where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(reader);
            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            // 作用域只读：锁内把缓存实例交 reader 计算派生值，实例引用不回传给调用方（K8 强约束）。
            return WithGate(filePath, () => reader(GetCore<T>(entry)));
        }

        /// <inheritdoc />
        public void Set<T>(T value, string? path = null) where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(value);

            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            WithGate(filePath, () => SetCore(entry, filePath, value));
        }

        /// <inheritdoc />
        public T Update<T>(Action<T> update, string? path = null) where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(update);

            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            return WithGate(filePath, () =>
            {
                T value = GetCore<T>(entry);
                update(value);
                SetCore(entry, filePath, value);
                return value;
            });
        }

        /// <inheritdoc />
        public T Reload<T>(string? path = null) where T : class, new()
        {
            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            return WithGate(filePath, () =>
            {
                entry.IsStale = true;
                return LoadCore<T>(entry);
            });
        }

        /// <inheritdoc />
        public T Reset<T>(string? path = null) where T : class, IConfigItem, new()
        {
            T value = new();
            value.ResetToDefault();
            Set(value, path);
            return value;
        }

        #endregion

        #region 强类型配置：异步

        /// <inheritdoc />
        public Task<T> GetAsync<T>(string? path = null, CancellationToken cancellationToken = default) where T : class, new()
        {
            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            // F2/K8：与同步 Get 对称，在锁内对加载结果做深拷贝后交出副本。
            return WithGateAsync(filePath, async () =>
                _storage.Clone(await GetCoreAsync<T>(entry, cancellationToken).ConfigureAwait(false)), cancellationToken);
        }

        /// <inheritdoc />
        public Task<TResult> PeekAsync<T, TResult>(Func<T, TResult> reader, string? path = null, CancellationToken cancellationToken = default) where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(reader);
            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            return WithGateAsync(filePath, async () => reader(await GetCoreAsync<T>(entry, cancellationToken).ConfigureAwait(false)), cancellationToken);
        }

        /// <inheritdoc />
        public Task SetAsync<T>(T value, string? path = null, CancellationToken cancellationToken = default) where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(value);

            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            return WithGateAsync(filePath, () => SetCoreAsync(entry, filePath, value, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public Task<T> UpdateAsync<T>(Action<T> update, string? path = null, CancellationToken cancellationToken = default) where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(update);

            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            return WithGateAsync(filePath, async () =>
            {
                T value = await GetCoreAsync<T>(entry, cancellationToken).ConfigureAwait(false);
                update(value);
                await SetCoreAsync(entry, filePath, value, cancellationToken).ConfigureAwait(false);
                return value;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<T> ReloadAsync<T>(string? path = null, CancellationToken cancellationToken = default) where T : class, new()
        {
            string filePath = _paths.ResolveFilePath(typeof(T), path);
            CacheEntry entry = GetEntry<T>(filePath);
            return WithGateAsync(filePath, async () =>
            {
                entry.IsStale = true;
                return await LoadCoreAsync<T>(entry, cancellationToken).ConfigureAwait(false);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<T> ResetAsync<T>(string? path = null, CancellationToken cancellationToken = default) where T : class, IConfigItem, new()
        {
            T value = new();
            value.ResetToDefault();
            await SetAsync(value, path, cancellationToken).ConfigureAwait(false);
            return value;
        }

        #endregion

        #region 缓存与路径查询

        /// <inheritdoc />
        public void InvalidateAll()
        {
            foreach (CacheEntry entry in _cache.Values)
            {
                WithGate(entry.FilePath, () => { entry.IsStale = true; });
            }
        }

        /// <inheritdoc />
        public string GetFilePath<T>(string? path = null) where T : class, new()
        {
            return _paths.ResolveFilePath(typeof(T), path);
        }

        /// <inheritdoc />
        public bool IsCached<T>(string? path = null) where T : class, new()
        {
            string filePath = _paths.ResolveFilePath(typeof(T), path);
            return _cache.TryGetValue(filePath, out CacheEntry? entry)
                && entry.Value is T
                && !entry.IsStale;
        }

        #endregion

        #region 自定义键值对配置：同步

        /// <inheritdoc />
        public object? GetValue(string section, string key, string? path = null)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGate(filePath, () => ReadValueCore(GetCore<CustomSettings>(entry), section, key));
        }

        /// <inheritdoc />
        public TValue? GetValue<TValue>(string section, string key, TValue? defaultValue = default, string? path = null)
        {
            return ConvertValue(GetValue(section, key, path), defaultValue);
        }

        /// <inheritdoc />
        public void SetValue(string section, string key, object? value, string? path = null)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            WithGate(filePath, () =>
            {
                CustomSettings settings = GetCore<CustomSettings>(entry);
                WriteValueCore(settings, section, key, value);
                SetCore(entry, filePath, settings);
            });
        }

        /// <inheritdoc />
        public bool ContainsValue(string section, string key, string? path = null)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGate(filePath, () => ContainsValueCore(GetCore<CustomSettings>(entry), section, key));
        }

        /// <inheritdoc />
        public bool RemoveValue(string section, string key, string? path = null)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGate(filePath, () =>
            {
                CustomSettings settings = GetCore<CustomSettings>(entry);
                if (!RemoveValueCore(settings, section, key))
                {
                    return false;
                }
                SetCore(entry, filePath, settings);
                return true;
            });
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<string, object?> GetSection(string section, string? path = null)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGate(filePath, () => ReadSectionCore(GetCore<CustomSettings>(entry), section));
        }

        #endregion

        #region 自定义键值对配置：异步

        /// <inheritdoc />
        public Task<object?> GetValueAsync(string section, string key, string? path = null, CancellationToken cancellationToken = default)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGateAsync(filePath, async () =>
                ReadValueCore(await GetCoreAsync<CustomSettings>(entry, cancellationToken).ConfigureAwait(false), section, key),
                cancellationToken);
        }

        /// <inheritdoc />
        public async Task<TValue?> GetValueAsync<TValue>(string section, string key, TValue? defaultValue = default, string? path = null, CancellationToken cancellationToken = default)
        {
            object? raw = await GetValueAsync(section, key, path, cancellationToken).ConfigureAwait(false);
            return ConvertValue(raw, defaultValue);
        }

        /// <inheritdoc />
        public Task SetValueAsync(string section, string key, object? value, string? path = null, CancellationToken cancellationToken = default)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGateAsync(filePath, async () =>
            {
                CustomSettings settings = await GetCoreAsync<CustomSettings>(entry, cancellationToken).ConfigureAwait(false);
                WriteValueCore(settings, section, key, value);
                await SetCoreAsync(entry, filePath, settings, cancellationToken).ConfigureAwait(false);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> ContainsValueAsync(string section, string key, string? path = null, CancellationToken cancellationToken = default)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGateAsync(filePath, async () =>
                ContainsValueCore(await GetCoreAsync<CustomSettings>(entry, cancellationToken).ConfigureAwait(false), section, key),
                cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> RemoveValueAsync(string section, string key, string? path = null, CancellationToken cancellationToken = default)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGateAsync(filePath, async () =>
            {
                CustomSettings settings = await GetCoreAsync<CustomSettings>(entry, cancellationToken).ConfigureAwait(false);
                if (!RemoveValueCore(settings, section, key))
                {
                    return false;
                }
                await SetCoreAsync(entry, filePath, settings, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyDictionary<string, object?>> GetSectionAsync(string section, string? path = null, CancellationToken cancellationToken = default)
        {
            string filePath = _paths.ResolveFilePath(typeof(CustomSettings), path);
            CacheEntry entry = GetEntry<CustomSettings>(filePath);
            return WithGateAsync(filePath, async () =>
                ReadSectionCore(await GetCoreAsync<CustomSettings>(entry, cancellationToken).ConfigureAwait(false), section),
                cancellationToken);
        }

        #endregion

        #region 信号量与事件

        /// <summary>
        /// 在文件信号量保护下执行操作，并在释放信号量之后触发暂存的加载失败事件
        /// </summary>
        private TResult WithGate<TResult>(string filePath, Func<TResult> action)
        {
            SemaphoreSlim gate = GateFor(filePath);
            gate.Wait();
            TResult result;
            ConfigLoadFailedEventArgs? failure;
            try
            {
                result = action();
                failure = TakePendingFailure(filePath);
            }
            finally
            {
                gate.Release();
            }
            RaiseLoadFailed(failure);
            return result;
        }

        private void WithGate(string filePath, Action action)
        {
            SemaphoreSlim gate = GateFor(filePath);
            gate.Wait();
            ConfigLoadFailedEventArgs? failure;
            try
            {
                action();
                failure = TakePendingFailure(filePath);
            }
            finally
            {
                gate.Release();
            }
            RaiseLoadFailed(failure);
        }

        private async Task<TResult> WithGateAsync<TResult>(string filePath, Func<Task<TResult>> action, CancellationToken cancellationToken)
        {
            SemaphoreSlim gate = GateFor(filePath);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            TResult result;
            ConfigLoadFailedEventArgs? failure;
            try
            {
                result = await action().ConfigureAwait(false);
                failure = TakePendingFailure(filePath);
            }
            finally
            {
                gate.Release();
            }
            RaiseLoadFailed(failure);
            return result;
        }

        private async Task WithGateAsync(string filePath, Func<Task> action, CancellationToken cancellationToken)
        {
            SemaphoreSlim gate = GateFor(filePath);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            ConfigLoadFailedEventArgs? failure;
            try
            {
                await action().ConfigureAwait(false);
                failure = TakePendingFailure(filePath);
            }
            finally
            {
                gate.Release();
            }
            RaiseLoadFailed(failure);
        }

        private SemaphoreSlim GateFor(string filePath)
        {
            return _fileGates.GetOrAdd(filePath, static _ => new SemaphoreSlim(1, 1));
        }

        private ConfigLoadFailedEventArgs? TakePendingFailure(string filePath)
        {
            if (_cache.TryGetValue(filePath, out CacheEntry? entry) && entry.PendingFailure is not null)
            {
                ConfigLoadFailedEventArgs failure = entry.PendingFailure;
                entry.PendingFailure = null;
                return failure;
            }
            return null;
        }

        private void RaiseLoadFailed(ConfigLoadFailedEventArgs? failure)
        {
            if (failure is not null)
            {
                // 加载失败属「可继续但已降级」：回退默认值，但必须让人在日志里看得到
                AppLogger.Error(
                    $"配置加载失败，已回退默认值：{failure.ConfigType.Name}（{Path.GetFileName(failure.FilePath)}）：{failure.Exception.Message}",
                    failure.Exception,
                    LogSource,
                    category: LogCategory.Config);
                ConfigLoadFailed?.Invoke(this, failure);
            }
        }

        private void OnConfigFileChanged(string filePath)
        {
            if (_disposed)
            {
                return;
            }

            if (_cache.TryGetValue(filePath, out CacheEntry? entry))
            {
                try
                {
                    WithGate(filePath, () => { entry.IsStale = true; });
                }
                catch (ObjectDisposedException)
                {
                    // 与 Dispose 竞争时信号量可能已释放，忽略即可
                    return;
                }
                ConfigChanged?.Invoke(this, new ConfigChangedEventArgs(entry.ConfigType, filePath));
            }
            else
            {
                ConfigChanged?.Invoke(this, new ConfigChangedEventArgs(null, filePath));
            }

            // 外部修改（手改/别的进程写）：只记一条属于「发生了一次变更」的事实，不记内容
            LogThrottle.Info(
                LogCategory.Config,
                $"cfg-change:{filePath}",
                $"配置文件被外部修改：{Path.GetFileName(filePath)}",
                TimeSpan.FromSeconds(2),
                LogSource);
        }

        #endregion

        #region 无锁核心实现（调用方必须已持有对应文件的信号量）

        private CacheEntry GetEntry<T>(string filePath) where T : class, new()
        {
            CacheEntry entry = _cache.GetOrAdd(filePath, p => new CacheEntry
            {
                ConfigType = typeof(T),
                FilePath = p
            });
            _watcher?.Watch(filePath);
            return entry;
        }

        private T GetCore<T>(CacheEntry entry) where T : class, new()
        {
            return entry.Value is T cached && !entry.IsStale ? cached : LoadCore<T>(entry);
        }

        private Task<T> GetCoreAsync<T>(CacheEntry entry, CancellationToken cancellationToken) where T : class, new()
        {
            return entry.Value is T cached && !entry.IsStale
                ? Task.FromResult(cached)
                : LoadCoreAsync<T>(entry, cancellationToken);
        }

        private T LoadCore<T>(CacheEntry entry) where T : class, new()
        {
            string filePath = entry.FilePath;
            try
            {
                T value;
                if (File.Exists(filePath))
                {
                    value = _storage.Read<T>(filePath);
                }
                else
                {
                    // 首次访问时生成默认配置文件
                    value = CreateDefault<T>();
                    WriteAndSuppress(filePath, value);
                }
                entry.Value = value;
                entry.IsStale = false;
                PostLoadCheck(entry, value);
                return value;
            }
            catch (Exception ex)
            {
                return HandleLoadFailure<T>(entry, ex);
            }
        }

        private async Task<T> LoadCoreAsync<T>(CacheEntry entry, CancellationToken cancellationToken) where T : class, new()
        {
            string filePath = entry.FilePath;
            try
            {
                T value;
                if (File.Exists(filePath))
                {
                    value = await _storage.ReadAsync<T>(filePath, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // 首次访问时生成默认配置文件
                    value = CreateDefault<T>();
                    await WriteAndSuppressAsync(filePath, value, cancellationToken).ConfigureAwait(false);
                }
                entry.Value = value;
                entry.IsStale = false;
                PostLoadCheck(entry, value);
                return value;
            }
            catch (OperationCanceledException)
            {
                // 取消不属于加载失败，不能因此把配置文件重置为默认值
                throw;
            }
            catch (Exception ex)
            {
                return await HandleLoadFailureAsync<T>(entry, ex, cancellationToken).ConfigureAwait(false);
            }
        }

        private void SetCore(CacheEntry entry, string filePath, object value)
        {
            PreSaveValidate(entry, value);
            WriteAndSuppress(filePath, value);
            entry.Value = value;
            entry.IsStale = false;
            ReportSaved(entry);
        }

        private async Task SetCoreAsync(CacheEntry entry, string filePath, object value, CancellationToken cancellationToken)
        {
            PreSaveValidate(entry, value);
            await WriteAndSuppressAsync(filePath, value, cancellationToken).ConfigureAwait(false);
            entry.Value = value;
            entry.IsStale = false;
            ReportSaved(entry);
        }

        /// <summary>
        /// 配置写入的唯一记录点：同一配置文件 2 秒内的多次写入合并为一条，
        /// 避免「界面上连续调个值」把日志刷成逐次回显。
        /// </summary>
        private static void ReportSaved(CacheEntry entry)
        {
            LogThrottle.Info(
                LogCategory.Config,
                $"cfg-write:{entry.FilePath}",
                $"配置已写入：{entry.ConfigType.Name}",
                TimeSpan.FromSeconds(2),
                LogSource);
        }

        private T HandleLoadFailure<T>(CacheEntry entry, Exception exception) where T : class, new()
        {
            entry.PendingFailure = new ConfigLoadFailedEventArgs(typeof(T), entry.FilePath, exception);
            T fallback = CreateDefault<T>();
            TryResetCorruptedFile(entry.FilePath, fallback);
            entry.Value = fallback;
            entry.IsStale = false;
            return fallback;
        }

        private async Task<T> HandleLoadFailureAsync<T>(CacheEntry entry, Exception exception, CancellationToken cancellationToken) where T : class, new()
        {
            entry.PendingFailure = new ConfigLoadFailedEventArgs(typeof(T), entry.FilePath, exception);
            T fallback = CreateDefault<T>();
            await TryResetCorruptedFileAsync(entry.FilePath, fallback, cancellationToken).ConfigureAwait(false);
            entry.Value = fallback;
            entry.IsStale = false;
            return fallback;
        }

        private static T CreateDefault<T>() where T : class, new()
        {
            T value = new();
            (value as IConfigItem)?.ResetToDefault();
            return value;
        }

        /// <summary>
        /// 写入文件并登记自身写入，避免监视器把本次写入当成外部修改
        /// </summary>
        private void WriteAndSuppress(string filePath, object value)
        {
            _storage.Write(filePath, value);
            SuppressWatcher(filePath);
        }

        private async Task WriteAndSuppressAsync(string filePath, object value, CancellationToken cancellationToken)
        {
            await _storage.WriteAsync(filePath, value, cancellationToken).ConfigureAwait(false);
            SuppressWatcher(filePath);
        }

        private void SuppressWatcher(string filePath)
        {
            if (_watcher is null)
            {
                return;
            }
            _watcher.Watch(filePath);
            try
            {
                _watcher.Suppress(filePath, File.GetLastWriteTimeUtc(filePath));
            }
            catch (Exception)
            {
                // 取不到写入时间时不登记抑制，最坏情况是多一次重载
            }
        }

        private void TryResetCorruptedFile(string filePath, object defaultValue)
        {
            try
            {
                BackupCorruptedFile(filePath);
                WriteAndSuppress(filePath, defaultValue);
            }
            catch (Exception)
            {
                // 重置失败时仍返回内存中的默认值，不影响调用方
            }
        }

        private async Task TryResetCorruptedFileAsync(string filePath, object defaultValue, CancellationToken cancellationToken)
        {
            try
            {
                BackupCorruptedFile(filePath);
                await WriteAndSuppressAsync(filePath, defaultValue, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 重置失败时仍返回内存中的默认值，不影响调用方
            }
        }

        private void BackupCorruptedFile(string filePath)
        {
            if (_options.BackupCorruptedFile && File.Exists(filePath))
            {
                string backupPath = $"{filePath}.corrupt-{DateTime.Now:yyyyMMddHHmmss}.bak";
                File.Move(filePath, backupPath, true);
            }
        }

        private static object? ReadValueCore(CustomSettings settings, string section, string key)
        {
            return settings.Items.TryGetValue(section, out Dictionary<string, object?>? items)
                && items is not null
                && items.TryGetValue(key, out object? value)
                    ? value
                    : null;
        }

        private static bool ContainsValueCore(CustomSettings settings, string section, string key)
        {
            return settings.Items.TryGetValue(section, out Dictionary<string, object?>? items)
                && items is not null
                && items.ContainsKey(key);
        }

        private static void WriteValueCore(CustomSettings settings, string section, string key, object? value)
        {
            if (!settings.Items.TryGetValue(section, out Dictionary<string, object?>? items) || items is null)
            {
                items = [];
                settings.Items[section] = items;
            }
            items[key] = value;
        }

        private static bool RemoveValueCore(CustomSettings settings, string section, string key)
        {
            return settings.Items.TryGetValue(section, out Dictionary<string, object?>? items)
                && items is not null
                && items.Remove(key);
        }

        private static IReadOnlyDictionary<string, object?> ReadSectionCore(CustomSettings settings, string section)
        {
            return settings.Items.TryGetValue(section, out Dictionary<string, object?>? items) && items is not null
                ? new Dictionary<string, object?>(items)
                : new Dictionary<string, object?>();
        }

        #endregion

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            if (_watcher is not null)
            {
                _watcher.FileChanged -= OnConfigFileChanged;
                _watcher.Dispose();
            }
            _cache.Clear();

            foreach (SemaphoreSlim gate in _fileGates.Values)
            {
                gate.Dispose();
            }
            _fileGates.Clear();
        }

        /// <summary>
        /// 将 json 中的原始值转换为目标类型。数值在 json 反序列化后通常为 long，需要按需转换。
        /// </summary>
        private static TValue? ConvertValue<TValue>(object? raw, TValue? defaultValue)
        {
            if (raw is null)
            {
                return defaultValue;
            }
            if (raw is TValue typed)
            {
                return typed;
            }

            try
            {
                Type target = typeof(TValue);
                Type underlying = Nullable.GetUnderlyingType(target) ?? target;
                if (underlying == typeof(object))
                {
                    return (TValue)raw;
                }
                // H7-C 档去掉了原先的 JToken 分支：json → object 的归一化已全部前置到
                // ConfigJsonConverters.JsonObjectJsonConverter（基元/数组/对象都拉平成 CLR 类型），
                // 走到这里的 raw 不再可能是 json 原语包装类型。
                // 顺带修好一个旧行为：迁移前嵌套对象读成 JObject，Convert.ChangeType 不支持会静默返回默认值；
                // 现在读成 Dictionary<string, object?>，按目标类型直接命中上面的 raw is TValue 分支。
                if (underlying.IsEnum)
                {
                    object parsed = raw is string text
                        ? Enum.Parse(underlying, text, true)
                        : Enum.ToObject(underlying, raw);
                    return (TValue)parsed;
                }
                if (raw is IConvertible)
                {
                    return (TValue)Convert.ChangeType(raw, underlying, CultureInfo.InvariantCulture);
                }
                return defaultValue;
            }
            catch (Exception)
            {
                return defaultValue;
            }
        }

        /// <summary>
        /// C11: 加载后版本检查与校验。先按 [ConfigRange] 注解校验（覆盖所有配置对象与嵌套项），
        /// 若配置对象实现 IConfigItem 再执行其 Validate。校验失败时设置 entry.PendingFailure，
        /// 由 WithGate 释放锁后自动触发 ConfigLoadFailed 事件。
        /// </summary>
        private void PostLoadCheck(CacheEntry entry, object value)
        {
            // 版本检查：当前实现简单记录版本，未来可在此加迁移链
            // 若文件反序列化后 Version 字段值与类的"目标版本"不一致，可扩展 IMigrationStep 执行升级
            // 现阶段保持 Version 字段作为钩子，不做自动迁移（研发阶段配置可重建）

            string? error = FirstValidationError(value);
            if (error is not null)
            {
                entry.PendingFailure = new ConfigLoadFailedEventArgs(
                    value.GetType(), entry.FilePath,
                    new InvalidOperationException($"配置校验失败: {error}"));
            }
        }

        /// <summary>
        /// C11: 保存前校验。按 [ConfigRange] 注解与 IConfigItem.Validate 收集错误，失败记日志但不阻止保存（软约束）。
        /// 校验失败时设置 entry.PendingFailure，由 WithGate 释放锁后自动触发 ConfigLoadFailed 事件。
        /// </summary>
        private void PreSaveValidate(CacheEntry entry, object value)
        {
            string? error = FirstValidationError(value);
            if (error is not null)
            {
                // 保存时校验失败走同一告警路径
                entry.PendingFailure = new ConfigLoadFailedEventArgs(
                    value.GetType(), entry.FilePath,
                    new InvalidOperationException($"保存校验失败: {error}"));
            }
        }

        /// <summary>
        /// 汇总两类校验来源并返回第一条非空错误（无错返回 null）：
        /// ① [ConfigRange] 注解校验（递归覆盖嵌套对象与集合），对所有配置对象生效；
        /// ② IConfigItem.Validate()（保留的自定义/非范围类校验）。
        /// </summary>
        private static string? FirstValidationError(object value)
        {
            foreach (string error in ConfigRangeValidator.Validate(value))
            {
                if (!string.IsNullOrWhiteSpace(error))
                {
                    return error; // 只报第一个错误，避免告警风暴
                }
            }

            if (value is AppFramework.Core.Config.Interface.IConfigItem configItem)
            {
                var errors = configItem.Validate();
                if (errors is not null)
                {
                    foreach (string error in errors)
                    {
                        if (!string.IsNullOrWhiteSpace(error))
                        {
                            return error;
                        }
                    }
                }
            }

            return null;
        }
    }
}
