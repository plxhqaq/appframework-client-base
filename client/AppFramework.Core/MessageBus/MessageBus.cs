using System.Collections.Concurrent;

namespace AppFramework.Core.MessageBus
{
    /// <summary>
    /// 通用消息总线实现。
    /// 按消息类型维护订阅列表，发布时对订阅者快照遍历，
    /// 单个订阅者异常被捕获且不影响其他订阅者。线程安全。
    /// </summary>
    public sealed class MessageBus : IMessageBus, IDisposable
    {
        private readonly ConcurrentDictionary<Type, List<SubscriptionEntry>> _subscriptions = new();
        private readonly object _lock = new();
        private bool _disposed;

        /// <inheritdoc />
        public void Publish<TMessage>(TMessage message) where TMessage : notnull
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(message);

            SubscriptionEntry[] snapshot = GetSnapshot<TMessage>();
            if (snapshot.Length == 0)
            {
                return;
            }

            foreach (SubscriptionEntry entry in snapshot)
            {
                try
                {
                    entry.InvokeSync(message);
                }
                catch
                {
                    // 订阅者异常被隔离，不影响其他订阅者与发布方
                }
            }
        }

        /// <inheritdoc />
        public async Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default) where TMessage : notnull
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(message);

            SubscriptionEntry[] snapshot = GetSnapshot<TMessage>();
            if (snapshot.Length == 0)
            {
                return;
            }

            foreach (SubscriptionEntry entry in snapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await entry.InvokeAsync(message, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // 订阅者异常被隔离，不影响其他订阅者与发布方
                }
            }
        }

        /// <inheritdoc />
        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : notnull
        {
            ArgumentNullException.ThrowIfNull(handler);

            SubscriptionEntry entry = new(message => handler((TMessage)message));
            AddSubscription<TMessage>(entry);
            return new SubscriptionToken(this, typeof(TMessage), entry);
        }

        /// <inheritdoc />
        public IDisposable Subscribe<TMessage>(Func<TMessage, CancellationToken, Task> handler) where TMessage : notnull
        {
            ArgumentNullException.ThrowIfNull(handler);

            SubscriptionEntry entry = new(
                syncHandler: message => handler((TMessage)message, CancellationToken.None).GetAwaiter().GetResult(),
                asyncHandler: (message, ct) => handler((TMessage)message, ct));
            AddSubscription<TMessage>(entry);
            return new SubscriptionToken(this, typeof(TMessage), entry);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _subscriptions.Clear();
        }

        /// <summary>
        /// 获取指定消息类型的订阅者快照，避免分发期间持锁
        /// </summary>
        private SubscriptionEntry[] GetSnapshot<TMessage>()
        {
            if (!_subscriptions.TryGetValue(typeof(TMessage), out List<SubscriptionEntry>? entries))
            {
                return [];
            }

            lock (_lock)
            {
                return [.. entries];
            }
        }

        /// <summary>
        /// 添加订阅条目到指定消息类型的订阅列表
        /// </summary>
        private void AddSubscription<TMessage>(SubscriptionEntry entry)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            List<SubscriptionEntry> entries = _subscriptions.GetOrAdd(typeof(TMessage), _ => new List<SubscriptionEntry>());
            lock (_lock)
            {
                entries.Add(entry);
            }
        }

        /// <summary>
        /// 移除订阅条目。由 <see cref="SubscriptionToken"/> 调用
        /// </summary>
        private void RemoveSubscription(Type messageType, SubscriptionEntry entry)
        {
            if (!_subscriptions.TryGetValue(messageType, out List<SubscriptionEntry>? entries))
            {
                return;
            }

            lock (_lock)
            {
                entries.Remove(entry);
                if (entries.Count == 0)
                {
                    // 空列表移除，避免长期累积空键
                    _subscriptions.TryRemove(new KeyValuePair<Type, List<SubscriptionEntry>>(messageType, entries));
                }
            }
        }

        /// <summary>
        /// 订阅条目。封装同步与异步两种分发委托
        /// </summary>
        private sealed class SubscriptionEntry
        {
            private readonly Action<object> _syncHandler;
            private readonly Func<object, CancellationToken, Task>? _asyncHandler;

            public SubscriptionEntry(Action<object> syncHandler, Func<object, CancellationToken, Task>? asyncHandler = null)
            {
                _syncHandler = syncHandler;
                _asyncHandler = asyncHandler;
            }

            /// <summary>
            /// 同步分发。优先使用异步委托的阻塞等待形式
            /// </summary>
            public void InvokeSync(object message)
            {
                if (_asyncHandler is not null)
                {
                    _asyncHandler(message, CancellationToken.None).GetAwaiter().GetResult();
                }
                else
                {
                    _syncHandler(message);
                }
            }

            /// <summary>
            /// 异步分发。仅同步委托时在线程池上直接执行
            /// </summary>
            public Task InvokeAsync(object message, CancellationToken cancellationToken)
            {
                return _asyncHandler is not null
                    ? _asyncHandler(message, cancellationToken)
                    : Task.Run(() => _syncHandler(message), cancellationToken);
            }
        }

        /// <summary>
        /// 订阅令牌。Dispose 后从总线中移除对应订阅
        /// </summary>
        private sealed class SubscriptionToken : IDisposable
        {
            private MessageBus? _owner;
            private readonly Type _messageType;
            private readonly SubscriptionEntry _entry;

            public SubscriptionToken(MessageBus owner, Type messageType, SubscriptionEntry entry)
            {
                _owner = owner;
                _messageType = messageType;
                _entry = entry;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _owner, null)?.RemoveSubscription(_messageType, _entry);
            }
        }
    }
}
