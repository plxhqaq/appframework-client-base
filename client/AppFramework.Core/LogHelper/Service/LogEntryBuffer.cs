using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Service
{
    /// <summary>
    /// 线程安全的内存日志缓冲，按写入顺序保留最近的若干条日志供界面查看与导出
    /// </summary>
    internal sealed class LogEntryBuffer
    {
        private readonly object _sync = new();
        private readonly Queue<LogEntry> _entries = new();
        private int _maxEntries;

        public LogEntryBuffer(int maxEntries)
        {
            _maxEntries = maxEntries;
        }

        /// <summary>
        /// 新增条目时触发，在锁外触发以避免处理程序回调造成死锁
        /// </summary>
        public event EventHandler<LogEntry>? EntryAdded;

        /// <summary>
        /// 清空条目时触发，在锁外触发以避免处理程序回调造成死锁
        /// </summary>
        public event EventHandler? EntryCleared;

        public int MaxEntries
        {
            get
            {
                lock (_sync)
                {
                    return _maxEntries;
                }
            }
            set
            {
                lock (_sync)
                {
                    _maxEntries = value;
                    TrimNoLock();
                }
            }
        }

        public void Add(LogEntry entry)
        {
            lock (_sync)
            {
                _entries.Enqueue(entry);
                TrimNoLock();
            }
            EntryAdded?.Invoke(this, entry);
        }

        public IReadOnlyList<LogEntry> Snapshot()
        {
            lock (_sync)
            {
                return _entries.ToArray();
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _entries.Clear();
            }
            EntryCleared?.Invoke(this, EventArgs.Empty);
        }

        private void TrimNoLock()
        {
            if (_maxEntries <= 0)
            {
                return;
            }
            while (_entries.Count > _maxEntries)
            {
                _entries.Dequeue();
            }
        }
    }
}
