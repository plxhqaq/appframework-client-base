using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Service
{
    /// <summary>
    /// 周期性日志节流：同一 key 在窗口内只落第一条，跨窗口后落一条并带上被压掉的次数。
    /// 用于「每次刷新都成立、但每次都说一遍没有信息量」的事件（配置派生冲突、心跳、重试、
    /// 进度回报），既保留事件存在的事实，又不把日志刷成噪音。
    /// <para>
    /// key 由调用方给出，建议以「事件类型:对象标识」拼装（如 <c>scaling-conflict</c>、
    /// <c>heartbeat:Station1</c>）。不同 key 互不影响。
    /// </para>
    /// </summary>
    public static class LogThrottle
    {
        /// <summary>默认节流窗口</summary>
        public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(30);

        /// <summary>键上限：超过后整体清空（日志节流不需要精确记忆，只防止长时间运行累积）</summary>
        private const int MaxKeys = 512;

        private sealed class State
        {
            public DateTime LastWriteUtc;
            public int Suppressed;
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<string, State> States = new(StringComparer.Ordinal);

        /// <summary>窗口节流的信息日志</summary>
        public static void Info(LogCategory category, string key, string message, TimeSpan? window = null, string source = "")
            => Write(LogLevel.Information, category, key, message, window, source);

        /// <summary>窗口节流的警告日志</summary>
        public static void Warn(LogCategory category, string key, string message, TimeSpan? window = null, string source = "")
            => Write(LogLevel.Warning, category, key, message, window, source);

        /// <summary>窗口节流的调试日志</summary>
        public static void Debug(LogCategory category, string key, string message, TimeSpan? window = null, string source = "")
            => Write(LogLevel.Debug, category, key, message, window, source);

        /// <summary>
        /// 节流判定与写入：窗口内重复调用直接丢弃并累计次数；跨窗口后写入并把累计次数附在消息末尾。
        /// </summary>
        private static void Write(LogLevel level, LogCategory category, string key, string message, TimeSpan? window, string source)
        {
            if (string.IsNullOrEmpty(key))
            {
                // 没有 key 就没有节流语义，按普通日志落
                AppLogger.Log(level, message, null, source, category);
                return;
            }

            TimeSpan effective = window is { } w && w > TimeSpan.Zero ? w : DefaultWindow;
            DateTime now = DateTime.UtcNow;
            int suppressed;

            lock (Sync)
            {
                if (States.Count > MaxKeys)
                {
                    States.Clear();
                }

                if (!States.TryGetValue(key, out State? state))
                {
                    States[key] = new State { LastWriteUtc = now };
                    suppressed = 0;
                }
                else if (now - state.LastWriteUtc < effective)
                {
                    state.Suppressed++;
                    return;
                }
                else
                {
                    suppressed = state.Suppressed;
                    state.Suppressed = 0;
                    state.LastWriteUtc = now;
                }
            }

            string text = suppressed > 0
                ? $"{message}（近 {(int)effective.TotalSeconds}s 内另有 {suppressed} 次同类）"
                : message;
            AppLogger.Log(level, text, null, source, category);
        }

        /// <summary>清空节流状态。仅供单元测试构造独立场景使用。</summary>
        internal static void ResetForTests()
        {
            lock (Sync)
            {
                States.Clear();
            }
        }
    }
}
