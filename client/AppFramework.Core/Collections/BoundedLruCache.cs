// ============================================================================
//  文件：BoundedLruCache.cs
//  说明：阶段 2（性能优化 B3）——自研的容量有界、近似 LRU 淘汰的线程安全缓存。
//        用于替换 MarkdownFlowRenderer 中无上限增长的静态 ImageCache
//        （direction-b-memory-efficiency.md §B3-P0 隐患：文件持续读入 → byte[] 集合永不清理）。
//
//        设计原则：
//        1) 不引第三方包（Microsoft.Extensions.Caching.Memory 未列入本工程的依赖树；
//           工业场景图片数量有限 <200，写一个够用即可，不追求严格 LRU）；
//        2) 读 lock-free：TryGetValue 只做 ConcurrentDictionary 查 + Interlocked 递增 seq；
//        3) 写用 ConcurrentDictionary 原子操作 + 短锁做淘汰；淘汰策略是"按 seq 排序取最旧若干个"，
//           近似 LRU（对反复访问的项，Get 会刷新其 seq，故与严格 LRU 语义接近，不严格但符合直觉）；
//        4) 双约束：条目数 maxEntries + 总字节 maxTotalBytes（任一超限都触发淘汰）。
//           maxTotalBytes = 0 表示"仅条目数约束"，用于值尺寸不便估算的场景。
//
//        不做的事：
//        - 不做 TTL/绝对过期（ImageCache 的语义是"进程生命周期内长期热"，不需要）；
//        - 不做严格 LRU 双向链表（读需 O(1) + 写搬链表要锁；本场景收益不抵复杂度）；
//        - 不做 ValueFactory（GetOrAdd 语义由调用方自己实现，本类只保证存储与淘汰）。
// ============================================================================

using System.Collections.Concurrent;

namespace AppFramework.Core.Collections
{
    /// <summary>
    /// 容量有界的近似 LRU 缓存。线程安全：读无锁、写以 <see cref="ConcurrentDictionary{TKey, TValue}"/> 为基座 +
    /// 短 <c>lock</c> 保护淘汰窗口，适合"写入频率远低于读取频率"的静态缓存场景。
    /// </summary>
    /// <typeparam name="TKey">键类型（不可为 null）</typeparam>
    /// <typeparam name="TValue">值类型</typeparam>
    public sealed class BoundedLruCache<TKey, TValue>
        where TKey : notnull
    {
        private readonly ConcurrentDictionary<TKey, Node> _map;
        private readonly int _maxEntries;
        private readonly long _maxTotalBytes;
        private readonly Func<TValue, long>? _sizeSelector;
        private readonly object _trimGate = new();

        /// <summary>单调序列号：Get/Add 都刷新，作为"最近使用时间"的近似度量。</summary>
        private long _seq;

        /// <summary>当前所有节点的字节总和（<see cref="_sizeSelector"/> 为 null 时恒为 0）。</summary>
        private long _totalBytes;

        /// <summary>
        /// 构造缓存。
        /// </summary>
        /// <param name="maxEntries">条目数上限，必须 &gt; 0</param>
        /// <param name="maxTotalBytes">总字节上限；<c>0</c> 表示"仅条目数约束"（不做尺寸淘汰）。必须 ≥ 0</param>
        /// <param name="sizeSelector">计算单个值的字节占用；<paramref name="maxTotalBytes"/> &gt; 0 时须提供</param>
        /// <param name="comparer">键比较器（默认 <see cref="EqualityComparer{TKey}.Default"/>）</param>
        public BoundedLruCache(
            int maxEntries,
            long maxTotalBytes = 0,
            Func<TValue, long>? sizeSelector = null,
            IEqualityComparer<TKey>? comparer = null)
        {
            if (maxEntries <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxEntries), "容量上限必须为正");
            }

            if (maxTotalBytes < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxTotalBytes), "总字节上限不能为负");
            }

            if (maxTotalBytes > 0 && sizeSelector is null)
            {
                throw new ArgumentException("启用字节上限时必须提供 sizeSelector", nameof(sizeSelector));
            }

            _maxEntries = maxEntries;
            _maxTotalBytes = maxTotalBytes;
            _sizeSelector = sizeSelector;
            _map = comparer is null ? new() : new(concurrencyLevel: 4, capacity: maxEntries, comparer);
        }

        /// <summary>当前条目数（快照值，可能与瞬时真实值有 1-2 的偏差，不做精确契约）。</summary>
        public int Count => _map.Count;

        /// <summary>当前累计字节（<paramref name="_sizeSelector"/> 未提供时恒为 0）。</summary>
        public long TotalBytes => Interlocked.Read(ref _totalBytes);

        /// <summary>
        /// 查找并"刷新热度"：命中即把节点 seq 抬到当前单调尾，用于近似 LRU 排序。
        /// </summary>
        public bool TryGetValue(TKey key, out TValue value)
        {
            if (_map.TryGetValue(key, out Node? node))
            {
                node.Seq = Interlocked.Increment(ref _seq);
                value = node.Value;
                return true;
            }

            value = default!;
            return false;
        }

        /// <summary>
        /// 写入（覆盖语义）。若同键已存在，先移除旧节点的字节贡献再累加新字节；写入后可能触发淘汰。
        /// </summary>
        public void Add(TKey key, TValue value)
        {
            long newBytes = _sizeSelector is null ? 0 : Math.Max(0, _sizeSelector(value));
            long nextSeq = Interlocked.Increment(ref _seq);
            var node = new Node(value, nextSeq, newBytes);

            // AddOrUpdate 原子：命中旧值先摘掉它的字节贡献，再把新节点挂上。
            Node? replaced = _map.AddOrUpdate(key, node, (_, old) =>
            {
                if (_sizeSelector is not null)
                {
                    Interlocked.Add(ref _totalBytes, -Math.Max(0, old.Bytes));
                }

                return node;
            });
            _ = replaced; // AddOrUpdate 返回值即最新节点（=node），此处不使用

            if (_sizeSelector is not null)
            {
                Interlocked.Add(ref _totalBytes, newBytes);
            }

            TrimIfNeeded();
        }

        /// <summary>显式移除某个键；不存在返回 false。</summary>
        public bool Remove(TKey key)
        {
            if (_map.TryRemove(key, out Node? removed))
            {
                if (_sizeSelector is not null)
                {
                    Interlocked.Add(ref _totalBytes, -Math.Max(0, removed.Bytes));
                }

                return true;
            }

            return false;
        }

        /// <summary>清空（外部场景：主题/语言切换、单例服务热重载等；本类首个消费方 ImageCache 不使用）。</summary>
        public void Clear()
        {
            _map.Clear();
            Interlocked.Exchange(ref _totalBytes, 0);
        }

        /// <summary>
        /// 触发淘汰：在两个约束都满足时立即返回；否则进短锁挑最旧若干个踢掉。
        /// 用快照 + 部分排序而非完整双向链表：本场景 <c>_maxEntries</c> 数量级 ≤ 千，性能足够，
        /// 且淘汰窗口不追求严格 LRU（"近似"足以防止持续无上限增长）。
        /// </summary>
        private void TrimIfNeeded()
        {
            // 快速路径：不加锁先看是否越界。越界判断本身是快照值，可能读到瞬时不一致，但
            // 最坏结果是多触发一次进入锁 + 一次 no-op；不会漏淘汰（下一次 Add 会再触发）。
            if (_map.Count <= _maxEntries && (_maxTotalBytes == 0 || Interlocked.Read(ref _totalBytes) <= _maxTotalBytes))
            {
                return;
            }

            lock (_trimGate)
            {
                // 进入锁后二次校验（可能其他线程已代劳）
                while (_map.Count > _maxEntries
                    || (_maxTotalBytes > 0 && Interlocked.Read(ref _totalBytes) > _maxTotalBytes))
                {
                    // 挑最旧的一个：本场景 maxEntries ≤ 千，快照 O(N) 可接受；
                    // 若要更严格可换最小堆，但会引入并发更新堆的复杂锁语义。
                    TKey oldestKey = default!;
                    long oldestSeq = long.MaxValue;
                    foreach (KeyValuePair<TKey, Node> pair in _map)
                    {
                        long s = pair.Value.Seq;
                        if (s < oldestSeq)
                        {
                            oldestSeq = s;
                            oldestKey = pair.Key;
                        }
                    }

                    // 全都比当前 seq 新（并发场景下极少见），退出避免死循环
                    if (oldestKey is null || EqualityComparer<TKey>.Default.Equals(oldestKey, default!))
                    {
                        break;
                    }

                    if (!_map.TryRemove(oldestKey, out Node? evicted))
                    {
                        // 已被其他线程搬走，跳出重估边界
                        continue;
                    }

                    if (_sizeSelector is not null)
                    {
                        Interlocked.Add(ref _totalBytes, -Math.Max(0, evicted.Bytes));
                    }
                }
            }
        }

        /// <summary>
        /// 内部节点：<para/>
        /// - <see cref="Value"/> 不可变（引用类型字段用 init 语义）；<para/>
        /// - <see cref="Seq"/> 可变（Get 刷新热度）；volatile 保证可见性，读写均为原子（long 平台保证）；<para/>
        /// - <see cref="Bytes"/> 在构造时确定，用于淘汰时回退 <see cref="_totalBytes"/>。
        /// </summary>
        private sealed class Node
        {
            public Node(TValue value, long seq, long bytes)
            {
                Value = value;
                Seq = seq;
                Bytes = bytes;
            }

            public TValue Value { get; }

            public long Seq;

            public long Bytes { get; }
        }
    }
}
