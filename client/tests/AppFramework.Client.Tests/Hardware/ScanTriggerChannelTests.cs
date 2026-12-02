using System.Net;
using System.Net.Sockets;
using System.Text;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Scan;
using AppFramework.Hardware.Scan.Ethernet.Plugins;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// 网口扫码枪独立触发通道护栏：描述符默认值/条件显隐，以及客户端角色单发、
/// 服务器角色向全部在线触发连接广播两条链路。
/// </summary>
public sealed class ScanTriggerChannelTests
{
    private static ConnectionPropertyDescriptor Desc(string key) =>
        EthernetScanPlugin.ClientInstance.ConnectionProperties.Single(p => p.Key == key);

    [Fact]
    public void TriggerProperties_DefaultsSharedWithHiddenRoleGroup()
    {
        ConnectionPropertyDescriptor link = Desc("TriggerLink");
        Assert.Equal(PropertyEditorKind.Choice, link.Kind);
        Assert.Equal("Shared", link.DefaultValue);
        Assert.True(link.AutoScanSection);
        Assert.NotNull(link.ChoicesProvider);
        Assert.Contains(link.ChoicesProvider!(), c => c.Value == "Shared");
        Assert.Contains(link.ChoicesProvider!(), c => c.Value == "Separate");

        ConnectionPropertyDescriptor role = Desc("TriggerRole");
        Assert.Equal(PropertyEditorKind.Choice, role.Kind);
        Assert.Equal("Client", role.DefaultValue);
        Assert.Equal("TriggerLink", role.VisibleWhenKey);
        Assert.NotNull(role.VisibleWhenValues);
        Assert.Contains("Separate", role.VisibleWhenValues);
        Assert.True(role.AutoScanSection);
        Assert.Contains("Client", role.ChoicesProvider!().Select(c => c.Value));
        Assert.Contains("Server", role.ChoicesProvider!().Select(c => c.Value));

        ConnectionPropertyDescriptor ip = Desc("TriggerIpAddress");
        Assert.Equal(string.Empty, ip.DefaultValue);
        Assert.Equal("TriggerLink", ip.VisibleWhenKey);
        Assert.Contains("Separate", ip.VisibleWhenValues!);
        Assert.True(ip.AutoScanSection);

        ConnectionPropertyDescriptor port = Desc("TriggerPort");
        Assert.Equal(PropertyEditorKind.Integer, port.Kind);
        Assert.Equal(1d, port.Min);
        Assert.Equal(65535d, port.Max);
        Assert.Equal("TriggerLink", port.VisibleWhenKey);
        Assert.Contains("Separate", port.VisibleWhenValues!);
        Assert.True(port.AutoScanSection);
    }

    [Fact]
    public async Task SeparateTrigger_ClientRole_SendsOnDedicatedConnection()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int triggerPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        ScanUtils scanner = new(
            new EthernetIPModel("127.0.0.1", 1, SocketConnectType.Client),
            new EthernetIPModel("127.0.0.1", triggerPort, SocketConnectType.Client));
        try
        {
            Task<Socket> accept = listener.AcceptSocketAsync();
            scanner.Send("TRIG");
            using Socket accepted = await accept.WaitAsync(TimeSpan.FromSeconds(5));
            byte[] buffer = new byte[8];
            int received = await accepted
                .ReceiveAsync(buffer, SocketFlags.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("TRIG", Encoding.ASCII.GetString(buffer, 0, received));
        }
        finally
        {
            scanner.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task SeparateTrigger_ClientRole_EagerConnectsOnStartAndLivesWithReceiveConnection()
    {
        TcpListener receive = new(IPAddress.Loopback, 0);
        receive.Start();
        TcpListener trigger = new(IPAddress.Loopback, 0);
        trigger.Start();
        int receivePort = ((IPEndPoint)receive.LocalEndpoint).Port;
        int triggerPort = ((IPEndPoint)trigger.LocalEndpoint).Port;
        ScanUtils scanner = new(
            new EthernetIPModel("127.0.0.1", receivePort, SocketConnectType.Client),
            new EthernetIPModel("127.0.0.1", triggerPort, SocketConnectType.Client));
        try
        {
            Task<Socket> acceptTrigger = trigger.AcceptSocketAsync();
            Task<Socket> acceptReceive = receive.AcceptSocketAsync();
            await scanner.StartAsync();
            using Socket triggerSocket = await acceptTrigger.WaitAsync(TimeSpan.FromSeconds(5));
            using Socket receiveSocket = await acceptReceive.WaitAsync(TimeSpan.FromSeconds(5));

            // 启动即预连触发端口：未发送前长连接已建立
            byte[] buffer = new byte[16];
            scanner.Send("ONE");
            int count = await triggerSocket.ReceiveAsync(buffer, SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("ONE", Encoding.ASCII.GetString(buffer, 0, count));

            // 第二次发送复用同一条长连接（未重建新连接）
            scanner.Send("TWO");
            count = await triggerSocket.ReceiveAsync(buffer, SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("TWO", Encoding.ASCII.GetString(buffer, 0, count));

            // 触发长连接随扫码枪接收连接生命周期关闭：Stop 后对端收到 FIN
            scanner.Stop();
            int eof = await triggerSocket.ReceiveAsync(buffer, SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, eof);
        }
        finally
        {
            scanner.Dispose();
            receive.Stop();
            trigger.Stop();
        }
    }

    [Fact]
    public async Task SeparateTrigger_ClientRole_ReconnectsWhenPeerClosesTriggerConnection()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int triggerPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        ScanUtils scanner = new(
            new EthernetIPModel("127.0.0.1", 1, SocketConnectType.Client),
            new EthernetIPModel("127.0.0.1", triggerPort, SocketConnectType.Client));
        List<string> received = [];
        TaskCompletionSource firstClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource serverCts = new();
        Task server = AcceptAndCloseAfterCommandAsync(listener, received, firstClosed, reset: false, serverCts.Token);
        try
        {
            scanner.Send("ONE");
            await firstClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100); // 等对端 FIN 到达本机

            // 枪处理完指令后关闭了触发连接：下次发送应自动重连并重发
            scanner.Send("TWO");
            await WaitUntilAsync(() => { lock (received) { return received.Count >= 2; } }, TimeSpan.FromSeconds(5));

            lock (received)
            {
                Assert.Equal(new[] { "ONE", "TWO" }, received.Take(2));
            }
        }
        finally
        {
            serverCts.Cancel();
            scanner.Dispose();
            listener.Stop();
            await server;
        }
    }

    [Fact]
    public async Task SeparateTrigger_ClientRole_ResendsAfterPeerReset()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int triggerPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        ScanUtils scanner = new(
            new EthernetIPModel("127.0.0.1", 1, SocketConnectType.Client),
            new EthernetIPModel("127.0.0.1", triggerPort, SocketConnectType.Client));
        List<string> received = [];
        TaskCompletionSource firstClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource serverCts = new();
        Task server = AcceptAndCloseAfterCommandAsync(listener, received, firstClosed, reset: true, serverCts.Token);
        try
        {
            scanner.Send("ONE");
            await firstClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100); // 等对端 RST 到达本机

            // 缓存连接被复位：发送报断链后应立即重建连接重发
            scanner.Send("TWO");
            await WaitUntilAsync(() => { lock (received) { return received.Count >= 2; } }, TimeSpan.FromSeconds(5));

            lock (received)
            {
                Assert.Equal(new[] { "ONE", "TWO" }, received.Take(2));
            }
        }
        finally
        {
            serverCts.Cancel();
            scanner.Dispose();
            listener.Stop();
            await server;
        }
    }

    [Fact]
    public async Task SeparateTrigger_ServerRole_BroadcastsToAllOnlineClients()
    {
        (int receivePort, int triggerPort) = ReserveFreePorts();
        ScanUtils scanner = new(
            new EthernetIPModel("127.0.0.1", receivePort, SocketConnectType.Server),
            new EthernetIPModel("127.0.0.1", triggerPort, SocketConnectType.Server));
        try
        {
            scanner.Start();

            using TcpClient first = new();
            using TcpClient second = new();
            await first.ConnectAsync(IPAddress.Loopback, triggerPort);
            await second.ConnectAsync(IPAddress.Loopback, triggerPort);

            bool delivered = await SendUntilBothReceiveAsync(scanner, first, second);
            Assert.True(delivered, "触发服务端广播未在超时内送达两个在线客户端");

            Assert.StartsWith("TRIG", await ReadAsciiAsync(first.GetStream()));
            Assert.StartsWith("TRIG", await ReadAsciiAsync(second.GetStream()));
        }
        finally
        {
            scanner.Dispose();
        }
    }

    /// <summary>模拟扫码枪：接受触发连接、收取一条指令后按 FIN（或 RST）关闭</summary>
    private static Task AcceptAndCloseAfterCommandAsync(
        TcpListener listener,
        List<string> received,
        TaskCompletionSource firstClosed,
        bool reset,
        CancellationToken token)
        => Task.Run(async () =>
        {
            int index = 0;
            while (!token.IsCancellationRequested)
            {
                Socket accepted;
                try
                {
                    accepted = await listener.AcceptSocketAsync(token);
                }
                catch (Exception)
                {
                    return;
                }

                int order = index++;
                _ = Task.Run(async () =>
                {
                    byte[] buffer = new byte[64];
                    try
                    {
                        int count = await accepted.ReceiveAsync(buffer, SocketFlags.None, token);
                        if (count > 0)
                        {
                            lock (received)
                            {
                                received.Add(Encoding.ASCII.GetString(buffer, 0, count));
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // 断开/取消：下方统一关闭
                    }
                    finally
                    {
                        if (reset)
                        {
                            accepted.LingerState = new LingerOption(true, 0);
                        }
                        accepted.Dispose();
                    }

                    if (order == 0)
                    {
                        firstClosed.TrySetResult();
                    }
                }, token);
            }
        }, token);

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("等待条件超时");
            }
            await Task.Delay(20);
        }
    }

    private static async Task<bool> SendUntilBothReceiveAsync(ScanUtils scanner, TcpClient first, TcpClient second)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            scanner.Send("TRIG");
            if (first.GetStream().DataAvailable && second.GetStream().DataAvailable)
            {
                return true;
            }
            await Task.Delay(20);
        }
        return false;
    }

    private static async Task<string> ReadAsciiAsync(NetworkStream stream)
    {
        byte[] buffer = new byte[64];
        int received = await stream
            .ReadAsync(buffer, 0, buffer.Length)
            .WaitAsync(TimeSpan.FromSeconds(5));
        return Encoding.ASCII.GetString(buffer, 0, received);
    }

    private static (int ReceivePort, int TriggerPort) ReserveFreePorts()
    {
        TcpListener first = new(IPAddress.Loopback, 0);
        TcpListener second = new(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        int receivePort = ((IPEndPoint)first.LocalEndpoint).Port;
        int triggerPort = ((IPEndPoint)second.LocalEndpoint).Port;
        first.Stop();
        second.Stop();
        return (receivePort, triggerPort);
    }
}
