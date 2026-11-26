using System.Collections.Concurrent;

namespace AppFramework.Core.Config.DataAccess
{
    /// <summary>
    /// 监视配置文件变更。支持多个目录（自定义存储位置可能分散在任意路径）、事件去抖，
    /// 并通过比对文件最后写入时间忽略自身写入触发的事件。
    /// </summary>
    internal sealed class ConfigFileWatcher : IDisposable
    {
        private sealed class Suppression
        {
            public DateTime LastWriteTimeUtc { get; init; }
            public DateTime ExpiresAt { get; init; }
        }

        private const int SuppressionWindowSeconds = 5;

        private readonly int _debounceMilliseconds;
        private readonly ConcurrentDictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Timer> _debounceTimers = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Suppression> _suppressions = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        /// <summary>
        /// 配置文件被外部修改、创建或删除时触发，参数为文件完整路径
        /// </summary>
        public event Action<string>? FileChanged;

        public ConfigFileWatcher(int debounceMilliseconds)
        {
            _debounceMilliseconds = Math.Max(50, debounceMilliseconds);
        }

        /// <summary>
        /// 开始监视指定配置文件所在的目录。目录不存在时静默跳过，待文件生成后再次调用即可。
        /// </summary>
        public void Watch(string filePath)
        {
            if (_disposed)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return;
            }
            _watchers.GetOrAdd(directory, CreateWatcher);
        }

        /// <summary>
        /// 登记一次自身写入，使随后由该写入触发的监视事件被忽略
        /// </summary>
        public void Suppress(string filePath, DateTime lastWriteTimeUtc)
        {
            if (_disposed)
            {
                return;
            }
            _suppressions[filePath] = new Suppression
            {
                LastWriteTimeUtc = lastWriteTimeUtc,
                ExpiresAt = DateTime.UtcNow.AddSeconds(SuppressionWindowSeconds)
            };
        }

        private FileSystemWatcher CreateWatcher(string directory)
        {
            FileSystemWatcher watcher = new(directory)
            {
                Filter = "*.json",
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime
            };
            watcher.Changed += (_, e) => OnFileSystemEvent(e.FullPath);
            watcher.Created += (_, e) => OnFileSystemEvent(e.FullPath);
            watcher.Renamed += (_, e) => OnFileSystemEvent(e.FullPath);
            watcher.Deleted += (_, e) => OnFileSystemEvent(e.FullPath);
            // 监视缓冲区溢出等错误不应影响主流程，下次访问配置时会重新加载
            watcher.Error += (_, _) => { };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }

        private void OnFileSystemEvent(string fullPath)
        {
            if (_disposed || IsTemporaryFile(fullPath) || IsSuppressed(fullPath))
            {
                return;
            }

            // 一次保存往往触发多个事件，用定时器合并
            Timer timer = _debounceTimers.GetOrAdd(
                fullPath,
                path => new Timer(state => OnDebounceElapsed((string)state!), path, Timeout.Infinite, Timeout.Infinite));
            timer.Change(_debounceMilliseconds, Timeout.Infinite);
        }

        private void OnDebounceElapsed(string fullPath)
        {
            if (_disposed || IsSuppressed(fullPath))
            {
                return;
            }
            FileChanged?.Invoke(fullPath);
        }

        private bool IsSuppressed(string fullPath)
        {
            if (!_suppressions.TryGetValue(fullPath, out Suppression? suppression))
            {
                return false;
            }
            if (DateTime.UtcNow >= suppression.ExpiresAt)
            {
                _suppressions.TryRemove(fullPath, out _);
                return false;
            }

            try
            {
                // 最后写入时间一致说明是本进程刚写入的内容，忽略
                return File.Exists(fullPath)
                    && File.GetLastWriteTimeUtc(fullPath) == suppression.LastWriteTimeUtc;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsTemporaryFile(string fullPath)
        {
            return fullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            foreach (Timer timer in _debounceTimers.Values)
            {
                timer.Dispose();
            }
            _debounceTimers.Clear();

            foreach (FileSystemWatcher watcher in _watchers.Values)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            _watchers.Clear();
            _suppressions.Clear();
        }
    }
}
