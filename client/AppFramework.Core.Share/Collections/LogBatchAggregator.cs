using System.Collections.Concurrent;

namespace AppFramework.Core.Share.Collections
{
    /// <summary>
    /// 攒窗批处理器：把高频"逐条入队"的更新事件合并成"按窗口批量出队"，用于降低 UI 通知压力。
    /// </summary>
    /// <typeparam name="T">条目类型</typeparam>
    /// <remarks>
    /// 阶段 1（性能优化 A3）：把 MainViewModel 的"每条日志一次 Add + RemoveAt"改造为
    /// "非 Error 攒 100ms 批量刷新、Error/Fatal 立即 flush"的语义。本类不含定时器与线程调度，
    /// 只做队列 + 判定 + 排空，方便单元测试。调度层（<c>DispatcherTimer</c> + <c>Dispatcher.BeginInvoke</c>）
    /// 由宿主 VM 承担。
    /// <para>
    /// 线程安全：入队来自任意生产者线程，出队由宿主在 UI 线程或 flush 触发点调用。
    /// </para>
    /// </remarks>
    public sealed class LogBatchAggregator<T>
    {
        private readonly ConcurrentQueue<T> _pending = new();
        private readonly Func<T, bool> _isUrgent;

        /// <summary>
        /// 构造批处理器。
        /// </summary>
        /// <param name="isUrgent">判定条目是否需要"立即 flush、不走攒窗"（例如 Error/Fatal 级日志）</param>
        public LogBatchAggregator(Func<T, bool> isUrgent)
        {
            ArgumentNullException.ThrowIfNull(isUrgent);
            _isUrgent = isUrgent;
        }

        /// <summary>当前未刷新条目数（近似值，用于诊断/测试）。</summary>
        public int PendingCount => _pending.Count;

        /// <summary>队列是否为空。</summary>
        public bool IsEmpty => _pending.IsEmpty;

        /// <summary>
        /// 入队一条。<b>返回 true 表示该条属于 urgent（宿主应立刻触发 flush）</b>；
        /// 返回 false 表示可以留给定时器窗口内批量刷新。
        /// </summary>
        public bool Enqueue(T item)
        {
            _pending.Enqueue(item);
            return _isUrgent(item);
        }

        /// <summary>
        /// 排空当前队列到一个新列表；调用后队列为空。返回空列表表示本轮无变更，宿主可跳过通知。
        /// </summary>
        public List<T> Drain()
        {
            var batch = new List<T>();
            while (_pending.TryDequeue(out T? item))
            {
                batch.Add(item);
            }

            return batch;
        }

        /// <summary>丢弃所有未刷新条目（例如"清空日志"事件时把队列里的也一起抹掉，避免僵尸追加）。</summary>
        public void Discard()
        {
            while (_pending.TryDequeue(out _))
            {
                // 丢弃
            }
        }
    }
}
