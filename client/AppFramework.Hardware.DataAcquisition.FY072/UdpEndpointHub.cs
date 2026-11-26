// ============================================================================
//  文件：UdpEndpointHub.cs
//  说明：FY072 UDP 端点共享 Hub（进程级）。落实「本机一个 (LocalIp,LocalPort)
//        只开一个 socket」：首个采集器订阅该本地端点时惰性建唯一 UdpClient 并起
//        单一接收循环，之后按每帧的**来源端点 (IP, 端口)** 精确路由给订阅它的采集器；
//        引用计数归零（最后一个订阅者释放）才关闭并移除该 socket。
//        - 多设备朝同一本地端口上行时不再各占 socket、不再串数据（现场核心诉求）。
//        - 下行（探测/写参数/控制）经同一共享 socket 发送，本机源端口即绑定的本地端口。
//        与 C1「HardwareRegistry 单一释放所有者」协同：采集器在断开/Dispose 时释放订阅，
//        Hub 自行管理 socket 生命周期，不参与 DI、不新增服务定位点。
// ============================================================================

using System.Net;
using System.Net.Sockets;

namespace AppFramework.Hardware.DataAcquisition.FY072;

/// <summary>
/// 收到一帧已按本采集器来源端点精确匹配、且通过 <see cref="Fy072UdpCollector.TryValidateFrame"/> 校验的数据回调。
/// </summary>
/// <param name="cmd">命令码</param>
/// <param name="data">数据域</param>
/// <param name="remote">来源端点</param>
public delegate void UdpFrameHandler(byte cmd, byte[] data, IPEndPoint remote);

/// <summary>
/// FY072 UDP 共享端点 Hub（静态、进程级、线程安全）。键 = 规范化后的 (本地 IP, 本地端口)。
/// </summary>
public static class UdpEndpointHub
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, SharedUdpEndpoint> Endpoints = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 来源端点路由判据（纯函数）：<paramref name="sourceKey"/> 为 null → 通配接受任意来源
    /// （未配置有效对端时兼容广播/回路测试）；非 null → <b>源 IP 与源端口皆须相等</b>
    /// （现场多设备共端口时，(DeviceIp, DevicePort) 唯一标识一台设备的上行来源）。
    /// </summary>
    public static bool MatchesSource(IPEndPoint? sourceKey, IPEndPoint? remote)
        => sourceKey is null
           || (remote is not null && remote.Address.Equals(sourceKey.Address) && remote.Port == sourceKey.Port);

    /// <summary>
    /// 为采集器在指定本地端点登记一个来源订阅；返回释放句柄（其 <see cref="UdpSubscription.Dispose"/> 幂等）。
    /// 首次订阅会惰性创建并绑定该端点的唯一 socket；绑定失败（特定网卡与全部网卡均失败）抛异常，由调用方按连接失败处理。
    /// </summary>
    /// <param name="localIp">本地监听 IP（不可解析时回退绑定全部网卡）</param>
    /// <param name="localPort">本地监听端口</param>
    /// <param name="sourceKey">本采集器认领的来源端点 (DeviceIp, DevicePort)；null 表示通配接收全部来源</param>
    /// <param name="onFrame">匹配到本采集器来源时的帧处理回调（在 Hub 接收线程执行，应快速非阻塞）</param>
    /// <param name="logSink">该采集器的收发/诊断日志汇（Hub 的接收异常/无效帧/无匹配丢弃按端点节流后广播至此）</param>
    public static UdpSubscription Subscribe(
        string localIp,
        int localPort,
        IPEndPoint? sourceKey,
        UdpFrameHandler onFrame,
        Action<string> logSink)
    {
        ArgumentNullException.ThrowIfNull(onFrame);
        ArgumentNullException.ThrowIfNull(logSink);

        string key = NormalizeKey(localIp, localPort);
        SharedUdpEndpoint endpoint;
        lock (Gate)
        {
            if (!Endpoints.TryGetValue(key, out endpoint!))
            {
                endpoint = new SharedUdpEndpoint(localIp, localPort, key);
                endpoint.Start(); // 绑定失败在此抛出，端点尚未入表，不留半初始化状态
                Endpoints[key] = endpoint;
            }

            var subscription = new UdpSubscription(endpoint, sourceKey, onFrame, logSink);
            endpoint.AddSubscriber(subscription);
            return subscription;
        }
    }

    /// <summary>释放订阅；该端点最后一个订阅者离开时关闭并移除 socket。由 <see cref="UdpSubscription.Dispose"/> 调用。</summary>
    internal static void Release(SharedUdpEndpoint endpoint, UdpSubscription subscription)
    {
        bool isLast;
        lock (Gate)
        {
            isLast = endpoint.RemoveSubscriber(subscription);
            if (isLast)
            {
                Endpoints.Remove(endpoint.Key);
            }
        }

        if (isLast)
        {
            endpoint.Shutdown();
        }
    }

    /// <summary>规范化共享键：可解析 IP 用其字面量，不可解析/空归一到 any，使具体网卡与全部网卡不误配。</summary>
    private static string NormalizeKey(string? localIp, int localPort)
    {
        string ip = IPAddress.TryParse(localIp, out IPAddress? parsed) ? parsed.ToString() : "any";
        return $"{ip}:{localPort}";
    }
}

/// <summary>
/// 采集器对某个共享端点的一次来源订阅句柄：持有其所属端点（用于经共享 socket 下行发送）、
/// 认领的来源键、帧回调与日志汇。<see cref="Dispose"/> 幂等，触发引用计数递减。
/// </summary>
public sealed class UdpSubscription
{
    private int _released;

    internal UdpSubscription(SharedUdpEndpoint endpoint, IPEndPoint? sourceKey, UdpFrameHandler handler, Action<string> logSink)
    {
        Endpoint = endpoint;
        SourceKey = sourceKey;
        Handler = handler;
        LogSink = logSink;
    }

    internal SharedUdpEndpoint Endpoint { get; }

    /// <summary>认领的来源端点；null 表示通配接收全部来源</summary>
    internal IPEndPoint? SourceKey { get; }

    internal UdpFrameHandler Handler { get; }

    internal Action<string> LogSink { get; }

    /// <summary>该共享 socket 实际绑定的本地端点（供采集器展示/日志）</summary>
    public IPEndPoint? BoundEndpoint => Endpoint.BoundEndpoint;

    /// <summary>经共享 socket 向设备端点发送一帧（本机源端口即绑定的本地端口）；返回已发送字节数。</summary>
    public int SendTo(byte[] frame, IPEndPoint deviceEp) => Endpoint.SendTo(frame, deviceEp);

    /// <summary>由 Hub 调用：把已校验、已匹配本订阅来源的一帧交采集器处理（异常兜底记日志，不影响其它订阅）。</summary>
    internal void Deliver(byte cmd, byte[] data, IPEndPoint remote)
    {
        try
        {
            Handler(cmd, data, remote);
        }
        catch (Exception ex)
        {
            LogSink($"处理帧异常：{ex.Message}");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 1)
        {
            return;
        }
        UdpEndpointHub.Release(Endpoint, this);
    }
}

/// <summary>
/// 一个本地端点 (LocalIp,LocalPort) 的唯一 socket 宿主：负责绑定、单一接收循环、
/// 帧校验与按来源路由、端点级节流日志、以及经同一 socket 的下行发送。
/// </summary>
internal sealed class SharedUdpEndpoint
{
    private readonly string _localIp;
    private readonly int _localPort;
    private readonly object _subGate = new();
    private readonly List<UdpSubscription> _subscribers = [];

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;

    // 端点级日志节流（socket 只一个，按端点节流避免 N 个订阅各刷一条）
    private DateTime _lastInvalidLogAt;
    private DateTime _lastNoMatchLogAt;
    private DateTime _lastRecvErrorLogAt;

    internal SharedUdpEndpoint(string localIp, int localPort, string key)
    {
        _localIp = localIp;
        _localPort = localPort;
        Key = key;
    }

    internal string Key { get; }

    internal IPEndPoint? BoundEndpoint { get; private set; }

    /// <summary>绑定并起单一接收循环；先试特定网卡地址，SocketException 回退绑定全部网卡（ReuseAddress 便于重启热重载）。</summary>
    internal void Start()
    {
        IPEndPoint bindEp = IPAddress.TryParse(_localIp, out IPAddress? localIp)
            ? new IPEndPoint(localIp, _localPort)
            : new IPEndPoint(IPAddress.Any, _localPort);

        UdpClient udp;
        try
        {
            udp = new UdpClient(bindEp);
        }
        catch (SocketException)
        {
            // 指定网卡地址不可用（拔线/换网）：回退绑定全部网卡
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, _localPort));
            bindEp = new IPEndPoint(IPAddress.Any, _localPort);
        }

        try
        {
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        }
        catch
        {
            // 部分平台不支持该选项，忽略
        }

        _udp = udp;
        BoundEndpoint = bindEp;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    internal void AddSubscriber(UdpSubscription subscription)
    {
        lock (_subGate)
        {
            _subscribers.Add(subscription);
        }
    }

    /// <summary>移除订阅；返回 true 表示这是最后一个订阅者（调用方据此关闭 socket）。</summary>
    internal bool RemoveSubscriber(UdpSubscription subscription)
    {
        lock (_subGate)
        {
            bool removed = _subscribers.Remove(subscription);
            return removed && _subscribers.Count == 0;
        }
    }

    /// <summary>经共享 socket 下行发送（未启动则抛异常，由上层按连接失效处理）。</summary>
    internal int SendTo(byte[] frame, IPEndPoint deviceEp)
    {
        UdpClient udp = _udp ?? throw new InvalidOperationException("共享 UDP socket 未启动");
        return udp.Send(frame, frame.Length, deviceEp);
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        UdpClient udp = _udp!;
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                // Shutdown 已释放 socket，正常退出
                break;
            }
            catch (Exception ex)
            {
                // 与旧逐采集器接收循环语义一致：记录后退出（socket 层错误对全部订阅者同时生效，上层据新鲜度判离线）
                LogRecvErrorThrottled($"接收异常：{ex.Message}");
                break;
            }

            if (!Fy072UdpCollector.TryValidateFrame(result.Buffer, out byte cmd, out byte[] data))
            {
                LogInvalidThrottled(result.Buffer, result.RemoteEndPoint);
                continue;
            }

            // 快照订阅者在锁外回调，避免处理耗时阻塞 订阅/退订
            UdpSubscription[] snapshot;
            lock (_subGate)
            {
                snapshot = [.. _subscribers];
            }

            int matched = 0;
            foreach (UdpSubscription sub in snapshot)
            {
                if (UdpEndpointHub.MatchesSource(sub.SourceKey, result.RemoteEndPoint))
                {
                    sub.Deliver(cmd, data, result.RemoteEndPoint);
                    matched++;
                }
            }

            if (matched == 0)
            {
                LogNoMatchThrottled(result.RemoteEndPoint);
            }
        }
    }

    /// <summary>关闭 socket 与接收循环（幂等）。仅在最后一个订阅者离开时由 Hub 调用。</summary>
    internal void Shutdown()
    {
        CancellationTokenSource? cts = _cts;
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
            _cts = null;
        }

        UdpClient? udp = _udp;
        if (udp is not null)
        {
            try
            {
                udp.Dispose();
            }
            catch
            {
                // 忽略释放异常
            }
            _udp = null;
        }
        BoundEndpoint = null;
    }

    private void Broadcast(string message)
    {
        UdpSubscription[] snapshot;
        lock (_subGate)
        {
            snapshot = [.. _subscribers];
        }
        foreach (UdpSubscription sub in snapshot)
        {
            try
            {
                sub.LogSink(message);
            }
            catch
            {
                // 日志汇异常不得影响接收
            }
        }
    }

    private void LogInvalidThrottled(byte[] frame, IPEndPoint remote)
    {
        DateTime now = DateTime.Now;
        if ((now - _lastInvalidLogAt).TotalSeconds < 1)
        {
            return;
        }
        _lastInvalidLogAt = now;
        Broadcast($"RX[{remote}] 无效帧(帧头/帧长/CRC 校验失败) {Fy072UdpCollector.ToHex(frame)}");
    }

    private void LogNoMatchThrottled(IPEndPoint remote)
    {
        DateTime now = DateTime.Now;
        if ((now - _lastNoMatchLogAt).TotalSeconds < 1)
        {
            return;
        }
        _lastNoMatchLogAt = now;
        Broadcast($"RX[{remote}] 丢弃：无采集器认领该来源端点(IP:Port)（多设备共端口防串数）");
    }

    private void LogRecvErrorThrottled(string message)
    {
        DateTime now = DateTime.Now;
        if ((now - _lastRecvErrorLogAt).TotalSeconds < 1)
        {
            return;
        }
        _lastRecvErrorLogAt = now;
        Broadcast(message);
    }
}
