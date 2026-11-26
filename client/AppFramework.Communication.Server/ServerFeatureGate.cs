using AppFramework.Server.Shared.Enums;

namespace AppFramework.Communication.Server;

/// <summary>
/// 离线门禁（ST-11）：把 <see cref="IServerGateway"/> 的连接状态翻译为“某服务端功能是否可用”的可观察流，
/// 供 UI 绑定 <c>Visibility</c>/<c>IsEnabled</c>。放本工程（<c>Core.Share</c> 不反向依赖它）。
/// </summary>
/// <remarks>
/// ST-11 规则：功能仅在网关 <see cref="ServerConnectionState.Online"/> 时开放；
/// 禁用/离线/连接中一律关闭。未来按功能细分只需扩展 <see cref="Rule"/>。
/// 用纯 BCL <see cref="IObservable{T}"/> 手工实现映射+去重，不引第三方响应式库。
/// </remarks>
public sealed class ServerFeatureGate
{
    private readonly IServerGateway _gateway;

    public ServerFeatureGate(IServerGateway gateway)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    /// <summary>功能当前是否可用（同步快照）。</summary>
    public bool IsEnabled(ServerFeature feature) => Rule(feature, _gateway.State);

    /// <summary>
    /// 功能可用性流（含初始值 —— <see cref="IServerGateway.ObserveState"/> 携带当前状态，且相邻重复值去重）。
    /// </summary>
    public IObservable<bool> IsFeatureEnabled(ServerFeature feature) =>
        new FeatureEnabledObservable(_gateway, feature);

    private static bool Rule(ServerFeature feature, ServerConnectionState state) =>
        state == ServerConnectionState.Online;

    private sealed class FeatureEnabledObservable(IServerGateway gateway, ServerFeature feature) : IObservable<bool>
    {
        public IDisposable Subscribe(IObserver<bool> observer)
        {
            var bridge = new Bridge(observer, feature);
            bridge.Add(gateway.ObserveState().Subscribe(bridge));
            return bridge;
        }

        private sealed class Bridge(IObserver<bool> outer, ServerFeature feature) : IObserver<ServerConnectionState>, IDisposable
        {
            private readonly object _gate = new();
            private readonly List<IDisposable> _upstream = [];
            private bool? _last;

            public void Add(IDisposable d)
            {
                lock (_gate)
                {
                    _upstream.Add(d);
                }
            }

            public void OnNext(ServerConnectionState value)
            {
                bool enabled = Rule(feature, value);
                lock (_gate)
                {
                    if (_last == enabled)
                    {
                        return;
                    }

                    _last = enabled;
                }

                outer.OnNext(enabled);
            }

            public void OnError(Exception error) => outer.OnError(error);

            public void OnCompleted() => outer.OnCompleted();

            public void Dispose()
            {
                IDisposable[] snapshot;
                lock (_gate)
                {
                    snapshot = [.. _upstream];
                    _upstream.Clear();
                }

                foreach (IDisposable d in snapshot)
                {
                    d.Dispose();
                }
            }
        }
    }
}
