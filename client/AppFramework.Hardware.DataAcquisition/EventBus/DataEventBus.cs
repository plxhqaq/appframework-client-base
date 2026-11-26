using System.Threading.Channels;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.EventBus
{
    /// <summary>
    /// 基于 <see cref="Channel{T}"/> 的数据事件总线实现（F7 §3.8 改造）。
    /// <para>
    /// 扇出模型：<b>每订阅者一个有界队列 + 独立消费任务</b>。中央生产者通道读出的每条记录被投递到
    /// 各订阅者自己的队列，由该订阅者专属的消费任务处理——慢消费者只拖累自己，不再阻塞其他订阅者
    /// 与整条总线（消除旧实现的串行 await 扇出头阻塞）。
    /// </para>
    /// <para>
    /// 队列满时按该订阅者的 <see cref="BusDropPolicy"/> 处理并计入丢弃计数；订阅者异常记日志（含处理方类型），
    /// 连续 <see cref="_consecutiveFailureThreshold"/> 次异常自动摘除该订阅者并告警；提供 <see cref="GetMetrics"/> 快照。
    /// </para>
    /// 线程安全，支持多生产者多消费者。
    /// </summary>
    /// <typeparam name="T">事件数据类型</typeparam>
    public sealed class DataEventBus<T> : IDataEventBus<T>, IDisposable
    {
        private const int DefaultCentralCapacity = 1024;
        private const int DefaultSubscriberCapacity = 1024;
        private const int DefaultFailureThreshold = 5;

        private readonly Channel<DataCollectorRecord<T>> _channel;
        private readonly int _centralCapacity;
        private readonly int _subscriberCapacity;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _dispatchTask;

        // 订阅者管理：lock 保护列表读写，扇出循环中快照遍历
        private readonly List<SubscriptionEntry> _subscriptions = [];
        private readonly object _subscriptionLock = new();
        private readonly int _consecutiveFailureThreshold;
        private int _nextId;
        private long _publishedCount;
        private int _removedSubscribers;
        private bool _disposed;

        /// <summary>
        /// 创建事件总线实例（DI 使用的无参构造），启动后台扇出任务。采用默认容量与失败摘除阈值。
        /// </summary>
        public DataEventBus()
            : this(DefaultCentralCapacity, DefaultSubscriberCapacity, DefaultFailureThreshold)
        {
        }

        /// <summary>
        /// 创建事件总线实例并指定容量与失败摘除阈值（供测试/特定数据类型定制）。
        /// </summary>
        internal DataEventBus(int centralCapacity, int subscriberCapacity, int consecutiveFailureThreshold)
        {
            _subscriberCapacity = subscriberCapacity > 0 ? subscriberCapacity : DefaultSubscriberCapacity;
            _consecutiveFailureThreshold = consecutiveFailureThreshold > 0 ? consecutiveFailureThreshold : DefaultFailureThreshold;
            _centralCapacity = centralCapacity > 0 ? centralCapacity : DefaultCentralCapacity;

            // 中央生产者通道：有界 + Wait，保留对采集循环的背压（数据不丢），SingleReader=扇出任务
            _channel = Channel.CreateBounded<DataCollectorRecord<T>>(new BoundedChannelOptions(_centralCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });

            _dispatchTask = Task.Run(DispatchLoopAsync);
        }

        /// <inheritdoc />
        public ValueTask PublishAsync(DataCollectorRecord<T> record, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Interlocked.Increment(ref _publishedCount);
            return _channel.Writer.WriteAsync(record, cancellationToken);
        }

        /// <inheritdoc />
        public IDisposable Subscribe(Func<DataCollectorRecord<T>, CancellationToken, Task> handler)
            => Subscribe(handler, BusDropPolicy.Wait, _subscriberCapacity);

        /// <inheritdoc />
        public IDisposable Subscribe(Func<DataCollectorRecord<T>, CancellationToken, Task> handler, BusDropPolicy policy, int capacity)
        {
            ArgumentNullException.ThrowIfNull(handler);
            ObjectDisposedException.ThrowIf(_disposed, this);

            var entry = new SubscriptionEntry(handler, policy, capacity > 0 ? capacity : _subscriberCapacity);
            entry.Id = RegisterSubscription(entry);

            // 为该订阅者启动独立消费任务
            _ = Task.Run(() => ConsumeAsync(entry));

            return new SubscriptionToken(this, entry);
        }

        /// <inheritdoc />
        public IDisposable Subscribe(Action<DataCollectorRecord<T>> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            return Subscribe((record, _) =>
            {
                handler(record);
                return Task.CompletedTask;
            });
        }

        /// <inheritdoc />
        public DataEventBusMetrics GetMetrics()
        {
            SubscriptionEntry[] snapshot;
            lock (_subscriptionLock)
            {
                snapshot = [.. _subscriptions];
            }

            var subscribers = new List<SubscriberMetrics>(snapshot.Length);
            foreach (SubscriptionEntry entry in snapshot)
            {
                subscribers.Add(new SubscriberMetrics
                {
                    Id = entry.Id,
                    HandlerType = entry.HandlerTypeName,
                    Policy = entry.Policy,
                    Capacity = entry.Capacity,
                    QueueDepth = entry.Queue.Reader.CanCount ? entry.Queue.Reader.Count : 0,
                    ProcessedCount = Interlocked.Read(ref entry.ProcessedCount),
                    DroppedCount = Interlocked.Read(ref entry.DroppedCount),
                    FailureCount = Interlocked.Read(ref entry.FailureCount),
                    ConsecutiveFailures = Volatile.Read(ref entry.ConsecutiveFailures),
                    LastLatencyMs = entry.HasLatency ? entry.LastLatencyMs : null,
                    Removed = Volatile.Read(ref entry.Removed) != 0,
                });
            }

            return new DataEventBusMetrics
            {
                DataType = typeof(T).Name,
                PublishedCount = Interlocked.Read(ref _publishedCount),
                CentralQueueDepth = _channel.Reader.CanCount ? _channel.Reader.Count : 0,
                CentralSaturated = _channel.Reader.CanCount && _channel.Reader.Count >= _centralCapacity,
                ActiveSubscribers = subscribers.Count(s => !s.Removed),
                RemovedSubscribers = Volatile.Read(ref _removedSubscribers),
                Subscribers = subscribers,
            };
        }

        /// <summary>
        /// 释放事件总线：完成中央通道写入端、取消所有订阅者消费任务并等待扇出结束。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _channel.Writer.TryComplete();

            try
            {
                _cts.Cancel();
            }
            catch
            {
                // 忽略取消异常
            }

            // 结束所有订阅者消费任务
            SubscriptionEntry[] snapshot;
            lock (_subscriptionLock)
            {
                snapshot = [.. _subscriptions];
                _subscriptions.Clear();
            }
            foreach (SubscriptionEntry entry in snapshot)
            {
                entry.Queue.Writer.TryComplete();
            }

            try
            {
                _dispatchTask.Wait(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 忽略等待超时或异常
            }

            _cts.Dispose();
        }

        #region 私有

        private int RegisterSubscription(SubscriptionEntry entry)
        {
            lock (_subscriptionLock)
            {
                entry.Id = ++_nextId;
                _subscriptions.Add(entry);
                return entry.Id;
            }
        }

        private void RemoveSubscription(int id)
        {
            SubscriptionEntry? target;
            lock (_subscriptionLock)
            {
                target = _subscriptions.Find(s => s.Id == id);
                _subscriptions.RemoveAll(s => s.Id == id);
            }
            target?.Queue.Writer.TryComplete();
        }

        /// <summary>
        /// 扇出循环：从中央通道读记录，投递到各订阅者自己的有界队列。
        /// 先做非阻塞（Drop 策略）投递，再做可能阻塞的 Wait 投递，使慢的 Wait 订阅者不拖累 Drop 订阅者。
        /// </summary>
        private async Task DispatchLoopAsync()
        {
            try
            {
                await foreach (DataCollectorRecord<T> record in _channel.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
                {
                    SubscriptionEntry[] snapshot;
                    lock (_subscriptionLock)
                    {
                        snapshot = [.. _subscriptions];
                    }

                    // 1) 非阻塞投递：Drop* 策略队列满即按策略丢弃并计数，绝不阻塞扇出
                    List<SubscriptionEntry>? waitTargets = null;
                    foreach (SubscriptionEntry entry in snapshot)
                    {
                        if (Volatile.Read(ref entry.Removed) != 0)
                        {
                            continue;
                        }

                        if (entry.Policy == BusDropPolicy.Wait)
                        {
                            (waitTargets ??= []).Add(entry);
                            continue;
                        }

                        EnqueueNonBlocking(entry, record);
                    }

                    // 2) 阻塞投递：Wait 策略保留背压语义（保证不丢，慢则反压扇出）
                    if (waitTargets is not null)
                    {
                        foreach (SubscriptionEntry entry in waitTargets)
                        {
                            try
                            {
                                await entry.Queue.Writer.WriteAsync(record, _cts.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                            catch (ChannelClosedException)
                            {
                                // 该订阅者已摘除/取消，跳过
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 正常取消，忽略
            }
            catch (ChannelClosedException)
            {
                // 中央通道已关闭，正常退出
            }
        }

        /// <summary>
        /// 非阻塞投递到订阅者队列并按策略处理溢出。用 TryWrite 判定满，满时按 DropWrite/DropOldest 丢弃并计数。
        /// </summary>
        private static void EnqueueNonBlocking(SubscriptionEntry entry, DataCollectorRecord<T> record)
        {
            if (entry.Queue.Writer.TryWrite(record))
            {
                return;
            }

            // 队列满
            if (entry.Policy == BusDropPolicy.DropWrite)
            {
                Interlocked.Increment(ref entry.DroppedCount);
                return;
            }

            // DropOldest：挤掉队头最旧一条，再写入最新
            if (entry.Queue.Reader.TryRead(out _))
            {
                Interlocked.Increment(ref entry.DroppedCount);
            }

            // 极端并发下若仍写不进，退化为丢弃新记录并计数，保证不阻塞扇出
            if (!entry.Queue.Writer.TryWrite(record))
            {
                Interlocked.Increment(ref entry.DroppedCount);
            }
        }

        /// <summary>
        /// 单个订阅者的消费循环：读取自己的队列，调用处理委托并做异常隔离/留痕/自动摘除。
        /// </summary>
        private async Task ConsumeAsync(SubscriptionEntry entry)
        {
            try
            {
                await foreach (DataCollectorRecord<T> record in entry.Queue.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
                {
                    if (Volatile.Read(ref entry.Removed) != 0)
                    {
                        break;
                    }

                    try
                    {
                        await entry.Handler(record, _cts.Token).ConfigureAwait(false);

                        Interlocked.Increment(ref entry.ProcessedCount);
                        Volatile.Write(ref entry.ConsecutiveFailures, 0);

                        // 端到端延迟：记录时间戳（毫秒）到被消费时刻（指标用途，非精同步，直接写）
                        double latency = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - record.Timestamp;
                        if (latency >= 0)
                        {
                            entry.LastLatencyMs = latency;
                            entry.HasLatency = true;
                        }
                    }
                    catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                    {
                        // 总线关闭，正常退出
                        return;
                    }
                    catch (Exception ex)
                    {
                        int consecutive = Interlocked.Increment(ref entry.ConsecutiveFailures);
                        Interlocked.Increment(ref entry.FailureCount);
                        AppLogger.Error($"[DataEventBus<{typeof(T).Name}>] 订阅者 #{entry.Id}（{entry.HandlerTypeName}）处理异常（连续第 {consecutive} 次）：{ex.Message}", ex, "EventBus", category: LogCategory.Device);

                        if (consecutive >= _consecutiveFailureThreshold)
                        {
                            Volatile.Write(ref entry.Removed, 1);
                            Interlocked.Increment(ref _removedSubscribers);
                            AppLogger.Error($"[DataEventBus<{typeof(T).Name}>] 订阅者 #{entry.Id}（{entry.HandlerTypeName}）连续 {consecutive} 次处理异常，已自动摘除该订阅者", "EventBus", category: LogCategory.Device);
                            entry.Queue.Writer.TryComplete();
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 正常取消，忽略
            }
            catch (ChannelClosedException)
            {
                // 队列已关闭，正常退出
            }
        }

        #endregion

        #region 内部类型

        private sealed class SubscriptionEntry
        {
            public int Id { get; set; }
            public Func<DataCollectorRecord<T>, CancellationToken, Task> Handler { get; }
            public BusDropPolicy Policy { get; }
            public int Capacity { get; }
            public Channel<DataCollectorRecord<T>> Queue { get; }
            public string HandlerTypeName { get; }

            // 指标计数器（Interlocked/Volatile 访问）
            public long ProcessedCount;
            public long DroppedCount;
            public long FailureCount;
            public int ConsecutiveFailures;
            public double LastLatencyMs;
            public bool HasLatency;
            public int Removed;

            public SubscriptionEntry(Func<DataCollectorRecord<T>, CancellationToken, Task> handler, BusDropPolicy policy, int capacity)
            {
                Handler = handler;
                Policy = policy;
                Capacity = capacity;
                HandlerTypeName = ResolveHandlerName(handler);

                // 订阅者队列统一用 Wait 模式创建（永不隐式丢），是否丢弃由扇出逻辑按 Policy 显式控制并计数
                Queue = Channel.CreateBounded<DataCollectorRecord<T>>(new BoundedChannelOptions(capacity)
                {
                    FullMode = BoundedChannelFullMode.Wait,
                    SingleReader = true,
                    SingleWriter = false
                });
            }

            private static string ResolveHandlerName(Func<DataCollectorRecord<T>, CancellationToken, Task> handler)
            {
                var method = handler.Method;
                string? owner = method.DeclaringType?.Name;
                return string.IsNullOrEmpty(owner) ? handler.GetType().Name : $"{owner}.{method.Name}";
            }
        }

        private sealed class SubscriptionToken : IDisposable
        {
            private readonly DataEventBus<T> _bus;
            private readonly SubscriptionEntry _entry;
            private bool _disposed;

            public SubscriptionToken(DataEventBus<T> bus, SubscriptionEntry entry)
            {
                _bus = bus;
                _entry = entry;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _bus.RemoveSubscription(_entry.Id);
            }
        }

        #endregion
    }
}
