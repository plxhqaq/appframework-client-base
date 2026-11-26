using AppFramework.Server.Shared.Enums;

namespace AppFramework.Communication.Server;

/// <summary>
/// 极简“带当前值”的 <see cref="IObservable{T}"/> 源（BehaviorSubject 语义：新订阅立即收到最新值）。
/// 纯 BCL 实现，不引第三方响应式库，避免向宿主编译图注入额外的 <c>Subscribe</c> 扩展造成歧义。
/// </summary>
/// <remarks>线程模型：状态从后台（SignalR 回调）推送，订阅方（UI）在 <c>OnNext</c> 内自行编组回主线程。</remarks>
internal sealed class ConnectionStateSource : IObservable<ServerConnectionState>
{
    private readonly object _gate = new();
    private readonly List<IObserver<ServerConnectionState>> _observers = [];
    private ServerConnectionState _current;
    private bool _completed;

    public ConnectionStateSource(ServerConnectionState initial)
    {
        _current = initial;
    }

    /// <summary>最近一次推送的值（订阅初始回放用）。</summary>
    public ServerConnectionState Current
    {
        get { lock (_gate) { return _current; } }
    }

    public void OnNext(ServerConnectionState value)
    {
        IObserver<ServerConnectionState>[] snapshot;
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _current = value;
            snapshot = [.. _observers];
        }

        foreach (IObserver<ServerConnectionState> observer in snapshot)
        {
            observer.OnNext(value);
        }
    }

    public void OnCompleted()
    {
        IObserver<ServerConnectionState>[] snapshot;
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            snapshot = [.. _observers];
            _observers.Clear();
        }

        foreach (IObserver<ServerConnectionState> observer in snapshot)
        {
            observer.OnCompleted();
        }
    }

    public IDisposable Subscribe(IObserver<ServerConnectionState> observer)
    {
        ServerConnectionState initial;
        lock (_gate)
        {
            initial = _current;
            if (!_completed)
            {
                _observers.Add(observer);
            }
        }

        // 含初始值：先补发当前态，后续变更经 OnNext 推送
        observer.OnNext(initial);
        return new Subscription(this, observer);
    }

    private void Unsubscribe(IObserver<ServerConnectionState> observer)
    {
        lock (_gate)
        {
            _observers.Remove(observer);
        }
    }

    private sealed class Subscription(ConnectionStateSource source, IObserver<ServerConnectionState> observer) : IDisposable
    {
        private ConnectionStateSource? _source = source;

        public void Dispose()
        {
            ConnectionStateSource? s = Interlocked.Exchange(ref _source, null);
            s?.Unsubscribe(observer);
        }
    }
}
